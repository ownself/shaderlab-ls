using System;
using System.Collections.Generic;
using System.Linq;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Preprocessing;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class DeclarationMacroSplicingTests
    {
        public static IEnumerable<object[]> Shapes()
        {
            foreach (bool compatibility in new[] { false, true })
            foreach (string newline in new[] { "\n", "\r\n" })
            foreach (string context in new[] { "global", "cbuffer", "struct" })
            foreach (string separator in new[] { "", " ", "/**/", "indent" })
                yield return new object[] { newline, context, separator, compatibility };
        }
        [Theory]
        [InlineData("\n")]
        [InlineData("\r\n")]
        public void CompatibilityLeavesFunctionMacrosAndOrdinarySplicingUnchanged(string newline)
        {
            string text = "#define FUNCTION\\" + newline + "(x) x\n#define OBJECT\\" + newline + "float value;\nFUNCTION(7)\nfloat jo\\" + newline + "ined;\nOBJECT";
            var source = HlslSource.FromDocument(new TextSnapshot(text, 1));
            var environment = new MacroEnvironment();
            var result = environment.Process(source, "file:///controls.hlsl", defineContinuationPolicy: DefineContinuationPolicy.UnityObjectDefineContinuation);
            Assert.Empty(result.Limitations);
            Assert.Contains(result.Tokens, t => t.Text == "7");
            var joined = Assert.Single(result.Tokens, t => t.Text == "joined");
            Assert.Equal(2, joined.SourceParts.Count);
            Assert.Contains(result.Tokens, t => t.Text == "value");
            var conditional = ConditionalProcessor.Process(source, "file:///controls.hlsl", defineContinuationPolicy: DefineContinuationPolicy.UnityObjectDefineContinuation);
            Assert.Empty(conditional.Limitations);
        }
        [Theory]
        [MemberData(nameof(Shapes))]
        public void PhaseTwoAdjacencyDeterminesMacroIdentityAndDeclarationCompleteness(string newline, string context, string separator, bool compatibility)
        {
            bool joined = separator == "" && !compatibility;
            string text = "#define FIELDS" + (separator == "indent" ? "" : separator) + "\\" + newline +
                (separator == "indent" ? "  " : "") + "float4 a;\\" + newline + "float4 b;\\" + newline + "float4 c;" + newline;
            text += context == "global" ? "" : context == "cbuffer" ? "cbuffer Buffer {" : "struct Container {";
            text += "float4 before; FIELDS" + newline + "float after;";
            text += context == "global" ? "" : "};";
            const string uri = "file:///declaration-macro.hlsl";
            var snapshot = new TextSnapshot(text, 1);
            var input = GuardedPreprocessor.ProcessSegments(new[] { HlslSource.FromDocument(snapshot) }, uri, defineContinuationPolicy: compatibility ? DefineContinuationPolicy.UnityObjectDefineContinuation : DefineContinuationPolicy.Strict);
            Assert.True(input.Status == GuardedAnalysisStatus.Accepted, string.Join(";", input.Limitations));
            Assert.Equal(joined ? 0 : 1, input.Macros.Get("FIELDS").Count);
            Assert.Equal(joined ? 1 : 0, input.Macros.Get("FIELDSfloat4").Count);
            var tokens = input.Output.Fragments.SelectMany(f => GuardedExpansion.Expand(f, input.Macros, input.Conditions).Alternatives.SelectMany(a => a.Tokens)).ToArray();
            Assert.Equal(joined, tokens.Any(t => t.Text == "FIELDS"));
            Assert.Equal(joined ? 0 : 1, tokens.Count(t => t.Text == "a"));
            var after = Assert.Single(tokens, t => t.Text == "after");
            Assert.Equal(uri, after.Uri); Assert.Equal(text.IndexOf("after", StringComparison.Ordinal), after.Span.Start);
            if (!joined)
            {
                Assert.Equal(1, tokens.Count(t => t.Text == "b")); Assert.Equal(1, tokens.Count(t => t.Text == "c"));
            }
            var declarations = GuardedDeclarations.BuildStructural(input, new DependencySnapshot(new WorkspaceFileProvider(new DocumentStore())), uri, snapshot);
            Assert.Equal(joined ? GuardedAnalysisStatus.Unsupported : GuardedAnalysisStatus.Accepted, declarations.Status);
            if (joined && context != "struct")
            {
                var detail = Assert.Single(declarations.RejectionDetails);
                Assert.Equal("structuralCompleteness", detail.Stage);
                Assert.Equal(uri, detail.Uri);
                Assert.Equal(text.IndexOf("float after", StringComparison.Ordinal), detail.Span!.Value.Start);
            }
        }
    }
}
