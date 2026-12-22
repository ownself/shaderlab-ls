using System;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class ReferenceCandidateNameTests
    {
        [Theory]
        [InlineData("café")]
        [InlineData("éclair")]
        [InlineData("变量")]
        [InlineData("café٢")]
        [InlineData("_a٢")]
        [InlineData("ascii9")]
        public void WholeHintMatchesLexerAtEveryUtf16IdentifierPosition(string name)
        {
            var source = new TextSnapshot("(" + name + ")", 1);
            var identifier = Assert.Single(HlslLexer.Lex(source).Tokens, t => t.Kind == HlslTokenKind.Identifier);
            Assert.Equal(name, identifier.Text);
            for (int offset = identifier.Span.Start; offset < identifier.Span.End; offset++)
            { Assert.Equal(name, ReferenceCandidateName.At(source, offset, default)); }
            Assert.Null(ReferenceCandidateName.At(source, identifier.Span.End, default));
            Assert.Null(ReferenceCandidateName.At(source, 0, default));
            Assert.Equal(name, ReferenceCandidateName.At(new TextSnapshot(name, 1), name.Length - 1, default));
        }
        [Fact]
        public void LengthBoundNeverReturnsTruncatedPrefixOrSuffixAndCancellationIsObserved()
        {
            foreach (int length in new[] { 127, 128, 129, 300 })
            {
                string name = "é" + new string('a', length - 2) + "٢";
                var source = new TextSnapshot(name, 1);
                foreach (int offset in new[] { 0, length / 2, length - 1 })
                { Assert.Equal(length <= 128 ? name : null, ReferenceCandidateName.At(source, offset, default)); }
            }
            Assert.Null(ReferenceCandidateName.At(new TextSnapshot("123", 1), 1, default));
            Assert.Null(ReferenceCandidateName.At(new TextSnapshot("abc", 1), -1, default));
            Assert.Null(ReferenceCandidateName.At(new TextSnapshot("abc", 1), 3, default));
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => ReferenceCandidateName.At(new TextSnapshot("café", 1), 0, cancellation.Token));
        }
        [Theory]
        [InlineData("café", "parameter")]
        [InlineData("éclair", "parameter")]
        [InlineData("café٢", "local")]
        [InlineData("变量", "local")]
        [InlineData("café", "function")]
        [InlineData("éclair", "function")]
        public void ColdAndReadyExactSetsAtAsciiUnicodeAndLastCharacterAnchors(string name, string kind)
        {
            string root = Path.Combine(Path.GetTempPath(), "references-unicode-" + Guid.NewGuid()); Directory.CreateDirectory(root);
            try
            {
                string path = Path.Combine(root, "main.hlsl"), uri = new Uri(path).AbsoluteUri;
                string text = kind == "parameter" ? "float f(float " + name + "){return " + name + ";}"
                    : kind == "local" ? "float f(){float " + name + "=1;return " + name + ";}"
                    : "float " + name + "(){return 1;} float f(){return " + name + "();}";
                var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
                var provider = new WorkspaceFileProvider(store); var file = provider.Read(path)!;
                var analysis = new DocumentAnalysis(store.Get(uri)!, default, true);
                using var ready = new OnDemandReferenceIndex(provider,
                    new WorkspaceIndexConfiguration(new WorkspaceIndexScope(new[] { root }, Array.Empty<string>()), Array.Empty<string>(), true, true), new IncludeConfiguration(root));
                while (ready.Step(default)) { }
                int definition = text.IndexOf(name, StringComparison.Ordinal), use = text.LastIndexOf(name, StringComparison.Ordinal);
                foreach (int site in new[] { definition, use })
                for (int character = 0; character < name.Length; character++)
                foreach (bool declaration in new[] { false, true })
                {
                    int offset = site + character;
                    var cold = new CurrentDocumentReferences(file, analysis, provider, new IncludeConfiguration(root), offset, declaration, default, onDemand: true);
                    int[] expected = declaration ? new[] { definition, use } : new[] { use };
                    Assert.Equal(expected, cold.Result.References.Select(r => r.Span.Start).Order());
                    Assert.All(cold.Result.References, r => { Assert.Equal(uri, r.Uri); Assert.Equal(name.Length, r.Span.Length); });
                    Assert.Equal(kind == "function" ? ReferenceQueryState.Partial : ReferenceQueryState.Complete, cold.Result.State);
                    var result = ready.Query(uri, offset, declaration, default);
                    Assert.Equal(expected, result.References.Select(r => r.Span.Start).Order());
                    Assert.All(result.References, r => { Assert.Equal(uri, r.Uri); Assert.Equal(name.Length, r.Span.Length); });
                }
                // Half-open physical spans: punctuation just after a name is not an anchor.
                foreach (int offset in new[] { definition + name.Length, use + name.Length })
                {
                    Assert.Empty(new CurrentDocumentReferences(file, analysis, provider, new IncludeConfiguration(root), offset, true, default, onDemand: true).Result.References);
                    Assert.Empty(ready.Query(uri, offset, true, default).References);
                }
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
