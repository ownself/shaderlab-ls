using System;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Preprocessing;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class GuardedAggregateInitializerTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "aggregate-initializer-" + Guid.NewGuid());
        private readonly DocumentStore documents = new();
        public GuardedAggregateInitializerTests() { Directory.CreateDirectory(root); }
        public void Dispose() { Directory.Delete(root, true); }
        private GuardedDeclarations Analyze(string text, CancellationToken cancellation = default)
        {
            var host = new TextSnapshot(text, 1);
            var provider = new WorkspaceFileProvider(documents);
            string uri = new Uri(Path.Combine(root, "test.hlsl")).AbsoluteUri;
            var snapshot = new DependencySnapshot(provider);
            var preprocessing = GuardedEntry.Build(HlslSource.FromDocument(host), uri, provider,
                new IncludeConfiguration(root), dependencies: snapshot).Preprocessing;
            return GuardedDeclarations.BuildStructural(preprocessing, snapshot, uri, host, cancellation);
        }
        [Theory]
        [InlineData("static const float values[2] = {1, 2}, other[2] = {3, 4};")]
        [InlineData("static const float values[2][2] = {{1, 2}, {3, 4}};")]
        [InlineData("struct Data { float x; float y; }; static const Data value = {1, 2};")]
        [InlineData("float values[2] = {\n#ifdef SELECT\n1,\n#else\n2,\n#endif\n3};")]
        public void CompleteInitializerRetainsDeclarationAndPhysicalNames(string initializer)
        {
            var result = Analyze(initializer + "\nfloat f(){return 1;}");
            Assert.Equal(GuardedAnalysisStatus.Accepted, result.Status);
            Assert.Contains(result.Declarations, d => d.Symbol.Name == "f");
            Assert.All(result.Regions, r => Assert.Empty(r.Composition.Semantics.Parse.Diagnostics));
        }
        [Theory]
        [InlineData("float a[2] = {1, 2}")]
        [InlineData("float a[2] = {1 2};")]
        [InlineData("float a[2] = {1, ;};")]
        [InlineData("float a[2] = {1, 2}; nonsense @;")]
        [InlineData("float a[2] = {1, 2}\n#ifdef SELECT\n;\n#endif\n")]
        [InlineData("float a[2] = {\n#ifdef SELECT\n{1,\n#endif\n2};")]
        public void MalformedOrConditionallyUnfinishedInitializerDoesNotCertify(string text)
        {
            var result = Analyze(text);
            Assert.NotEqual(GuardedAnalysisStatus.Accepted, result.Status);
            Assert.Empty(result.Declarations);
        }
        [Theory]
        [InlineData("float f(float x=1, float2 v=float2(1,2)){return x;}")]
        [InlineData("float f(float x=1, float2 v=float2(1,2)){return x;} float later(){return f();}")]
        [InlineData("#define CLOSE }\nfloat f(float x=1, float2 v=float2(1,2)){return x; CLOSE\n")]
        [InlineData("#define BODY {return x;}\nfloat f(float x=1, float2 v=float2(1,2)) BODY\n")]
        public void DefaultParametersAndExpandedClosuresHaveClosedSemanticScopes(string text)
        {
            var result = Analyze(text);
            Assert.Equal(GuardedAnalysisStatus.Accepted, result.Status);
            Assert.All(result.Regions, r =>
            {
                Assert.Empty(r.Composition.Semantics.Parse.Diagnostics);
                Assert.All(r.Composition.Semantics.RootScope.Children, s => Assert.True(s.IsClosed));
            });
        }
        [Fact]
        public void NestedOverflowAndCancellationDoNotCertify()
        {
            Assert.NotEqual(GuardedAnalysisStatus.Accepted, Analyze("float a = " + new string('{', 65) + "1" + new string('}', 65) + ";").Status);
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() => Analyze("float a[2] = {1,2};", cancelled.Token));
        }
        [Theory]
        [InlineData("float a[2] = {missing(), 2};", "missing")]
        [InlineData("float a[2] = {f(1), 2};", "f(1)")]
        [InlineData("float a[2] = {f(), 2};", "f(),")]
        [InlineData("float a[2] = {1 2};", "f()")]
        public void InitializerQueriesDoNotInventFunctionBinding(string initializer, string anchorText)
        {
            string text = "Shader \"X\" { SubShader { Pass { HLSLPROGRAM\nfloat f(){return 1;}\n" + initializer + "\nENDHLSL\n} } }";
            string uri = new Uri(Path.Combine(root, "negative.shader")).AbsoluteUri;
            documents.Open(uri, "shaderlab", text, 1);
            var provider = new WorkspaceFileProvider(documents);
            var query = new CurrentDocumentReferences(provider.Read(new Uri(uri).LocalPath)!, new DocumentAnalysis(documents.Get(uri)!), provider,
                new IncludeConfiguration(root, analysisVariant: EditorAnalysisVariant.Editor), text.IndexOf(anchorText, StringComparison.Ordinal), true, default);
            Assert.Empty(query.Result.References);
        }
        [Fact]
        public void SharedFunctionReferencesRemainExactAndProgramIsolatedAroundHeaderInitializers()
        {
            string header = string.Concat(Enumerable.Range(0, 20).Select(i => "static const float constants" + i + "[2]={1,2};\n")) +
                "float large(){" + string.Concat(Enumerable.Repeat(";", 80)) + "return 1;}\n" + "struct Data { float x; float y; };\nstatic const Data data = {1,2};\nstatic const float table[2][2] = {{1,2},{3,4}}, other[2][2] = {{5,6},{7,8}};\nfloat f(){return 1;}\n";
            string headerPath = Path.Combine(root, "shared.hlsl"); File.WriteAllText(headerPath, header);
            const string pass = "Pass { HLSLPROGRAM\n#include \"shared.hlsl\"\nfloat g(){return f();}\nENDHLSL\n}";
            string text = "Shader \"X\" { SubShader {" + pass + pass + "}}";
            string uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
            documents.Open(uri, "shaderlab", text, 1);
            var provider = new WorkspaceFileProvider(documents);
            foreach (int anchor in new[] { text.IndexOf("f();", StringComparison.Ordinal), text.LastIndexOf("f();", StringComparison.Ordinal) })
            {
                var query = new CurrentDocumentReferences(provider.Read(new Uri(uri).LocalPath)!, new DocumentAnalysis(documents.Get(uri)!), provider,
                    new IncludeConfiguration(root, analysisVariant: EditorAnalysisVariant.Editor), anchor, true, default);
                Assert.True(query.Result.References.Count > 0, string.Join(";", query.RejectionDetails.Items.Select(d => d.Reason)));
                var expected = new[] { (new Uri(headerPath).AbsoluteUri, header.IndexOf("f()", StringComparison.Ordinal), 1), (uri, anchor, 1) };
                Assert.Equal(expected.OrderBy(x => x.Item1), query.Result.References.Select(r => (r.Uri, r.Span.Start, r.Span.Length)).OrderBy(x => x.Uri));
                Assert.Equal(ReferenceQueryState.Partial, query.Result.State);
            }
        }
    }
}
