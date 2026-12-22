using System;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class CurrentDocumentReferencesTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "current-references-" + Guid.NewGuid());
        private readonly DocumentStore documents = new();
        private readonly Xunit.Abstractions.ITestOutputHelper output;
        private string Uri => new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
        public CurrentDocumentReferencesTests(Xunit.Abstractions.ITestOutputHelper output) { this.output = output; Directory.CreateDirectory(root); }
        public void Dispose() { Directory.Delete(root, true); }
        private CurrentDocumentReferences Query(string text, int offset, bool declaration = true, CancellationToken token = default)
        {
            if (documents.Get(Uri) != null) { documents.Close(Uri); }
            documents.Open(Uri, "shaderlab", text, 1);
            var provider = new WorkspaceFileProvider(documents);
            return new CurrentDocumentReferences(provider.Read(new Uri(Uri).LocalPath)!, new DocumentAnalysis(documents.Get(Uri)!, token),
                provider, new IncludeConfiguration(root), offset, declaration, token);
        }
        private static string Program(string body) => "Shader \"X\" { SubShader { Pass { HLSLPROGRAM\n" + body + "\nENDHLSL\n} } }";
        private void Exact(CurrentDocumentReferences query, params int[] offsets)
        {
            Assert.Equal(offsets.Order(), query.Result.References.Select(r => r.Span.Start).Order());
            Assert.All(query.Result.References, r => { Assert.Equal(Uri, r.Uri); Assert.Equal(1, r.Span.Length); });
            Assert.Equal(offsets.Length, query.Result.References.Select(r => (r.Uri, r.Span)).Distinct().Count());
        }
        [Fact]
        public void QueryFilterSkipsUnrelatedProofsButRetainsCanonicalIdentityAndRequestIsolation()
        {
            string text = Program("float helper(){return 1;} float other(){return 2;} float use(){float x=0;" +
                string.Concat(Enumerable.Repeat("x=x+1;", 300)) + "return helper()+other();} float shadow(){float helper=0;return helper;}");
            documents.Open(Uri, "shaderlab", text, 1);
            var provider = new WorkspaceFileProvider(documents);
            var file = provider.Read(new Uri(Uri).LocalPath)!;
            var analysis = new DocumentAnalysis(documents.Get(Uri)!, default, true);
            // The old unfiltered cold build exhausts the unchanged512 proof quota
            // before reaching either helper use, despite sufficient structural budget.
            var unfilteredDetails = new ReferenceRejectionDetails();
            var unfiltered = RoutedReferencePostings.Build(file, analysis, provider, new IncludeConfiguration(root), new DependencySnapshot(provider),
                _ => { }, default, maximumTokens: 8192, maximumCallSiteWork: OnDemandReferenceIndex.MaximumSourceSiteWork, rejectionDetails: unfilteredDetails).ToArray();
            Assert.Contains(unfilteredDetails.Items, d => d.Reason.Contains("Binding proof cap"));
            Assert.DoesNotContain(unfiltered, p => !p.Declaration && p.Symbol.Name == "helper" && !p.Local);
            CurrentDocumentReferences Run(int offset, bool declaration) => new(file, analysis, provider, new IncludeConfiguration(root), offset, declaration, default, onDemand: true);
            using var ready = new OnDemandReferenceIndex(provider,
                new WorkspaceIndexConfiguration(new WorkspaceIndexScope(new[] { root }, Array.Empty<string>()), Array.Empty<string>(), true, true), new IncludeConfiguration(root));
            while (ready.Step(default)) { }
            foreach (string name in new[] { "helper", "other", "helper" })
            {
                int definition = text.IndexOf(name + "()", StringComparison.Ordinal), call = text.IndexOf("return helper()+other()", StringComparison.Ordinal) + 7 + (name == "other" ? 9 : 0);
                foreach (int anchor in new[] { definition, call })
                foreach (bool declaration in new[] { false, true })
                {
                    var cold = Run(anchor, declaration);
                    var expected = declaration ? new[] { definition, call } : new[] { call };
                    Assert.Equal(expected, cold.Result.References.Select(r => r.Span.Start));
                    Assert.All(cold.Result.References, r => { Assert.Equal(Uri, r.Uri); Assert.Equal(name.Length, r.Span.Length); });
                    Assert.Equal(ReferenceQueryState.Partial, cold.Result.State);
                    Assert.DoesNotContain(cold.RejectionDetails.Items, d => d.Reason.Contains("Binding proof cap"));
                    Assert.Equal(expected, ready.Query(Uri, anchor, declaration, default).References.Select(r => r.Span.Start).Order());
                }
            }
        }
        [Theory]
        [InlineData("#define ALIAS helper\n", "ALIAS()")]
        [InlineData("#define INVOKE() helper()\n", "INVOKE()")]
        public void WrittenMacroSpellingCannotAuthenticateExpandedHelper(string macro, string call)
        {
            string text = Program(macro + "float helper(){return 1;} float use(){return " + call + ";}");
            int definition = text.IndexOf("helper(){", StringComparison.Ordinal), anchor = text.LastIndexOf(call, StringComparison.Ordinal);
            var selected = Query(text, anchor);
            Assert.Empty(selected.Result.References);
            Assert.Equal(ReferenceQueryState.UnresolvedTarget, selected.Result.State);
            var helper = Query(text, definition);
            Assert.Equal(new[] { definition }, helper.Result.References.Select(r => r.Span.Start));
        }
        [Fact]
        public void AuthorizedColdOnDemandUsesSameSourceSiteBudgetWithoutChangingLegacy()
        {
            string text = Program("float f(float x){" + new string(' ', 65536) + string.Concat(Enumerable.Repeat("x=x+1;", 180)) + "return x;}");
            documents.Open(Uri, "shaderlab", text, 1);
            var provider = new WorkspaceFileProvider(documents);
            var file = provider.Read(new Uri(Uri).LocalPath)!;
            var analysis = new DocumentAnalysis(documents.Get(Uri)!, default, true);
            int offset = text.IndexOf("x)", StringComparison.Ordinal);
            var legacy = new CurrentDocumentReferences(file, analysis, provider, new IncludeConfiguration(root), offset, false, default, sourceLimit: 512 * 1024);
            Assert.Empty(legacy.Result.References);
            var cold = new CurrentDocumentReferences(file, analysis, provider, new IncludeConfiguration(root), offset, false, default, sourceLimit: 512 * 1024, onDemand: true);
            var expected = Enumerable.Range(0, text.Length).Where(i => text[i] == 'x' && i != offset).ToArray();
            Assert.Equal(expected, cold.Result.References.Select(r => r.Span.Start).Order());
            Assert.All(cold.Result.References, r => { Assert.Equal(Uri, r.Uri); Assert.Equal(1, r.Span.Length); });
            using var ready = new OnDemandReferenceIndex(provider,
                new WorkspaceIndexConfiguration(new WorkspaceIndexScope(new[] { root }, Array.Empty<string>()), Array.Empty<string>(), true, true), new IncludeConfiguration(root));
            while (ready.Step(default)) { }
            Assert.Equal(expected, ready.Query(Uri, offset, false, default).References.Select(r => r.Span.Start).Order());
            Assert.True(cold.IsCurrent(default));
            Assert.Equal(ReferenceQueryState.Complete, cold.Result.State);
        }
        [Fact]
        public void ParameterAndShadowedLocalHaveExactSeparateSetsFromDeclarationOrUse()
        {
            string text = Program("// 😀 UTF-16\nfloat f(float x){ x=1; {float x=2; x=3;} return x;} float g(float x){return x;}");
            int parameter = text.IndexOf("x)", StringComparison.Ordinal), first = text.IndexOf("x=1", StringComparison.Ordinal), last = text.IndexOf("return x", StringComparison.Ordinal) + 7;
            var query = Query(text, parameter);
            Exact(query, parameter, first, last);
            Assert.Equal(ReferenceQueryState.Complete, query.Result.State);
            Exact(Query(text, last, false), first, last);
            int inner = text.IndexOf("x=2", StringComparison.Ordinal), innerUse = text.IndexOf("x=3", StringComparison.Ordinal);
            Exact(Query(text, inner), inner, innerUse);
        }
        [Fact]
        public void FunctionsStayInActualProgramAndNeverClaimWorkspaceComplete()
        {
            string pass = "Pass { HLSLPROGRAM\nfloat f(){return 1;} float g(){return f();}\nENDHLSL\n}";
            string text = "Shader \"X\" { SubShader {" + pass + pass + "}}";
            int definition = text.IndexOf("f()", StringComparison.Ordinal), call = text.IndexOf("return f", StringComparison.Ordinal) + 7;
            var result = Query(text, definition);
            Exact(result, definition, call);
            Assert.Equal(ReferenceQueryState.Partial, result.Result.State);
            Exact(Query(text, call, false), call);
        }
        [Fact]
        public void SharedFunctionMultipleProgramOwnersAreRejectedRatherThanUnioned()
        {
            string text = "Shader \"X\" { SubShader { HLSLINCLUDE\nfloat f(){return 1;}\nENDHLSL\n" +
                "Pass { HLSLPROGRAM\nfloat g(){return f();}\nENDHLSL\n}" +
                "Pass { HLSLPROGRAM\nfloat h(){return f();}\nENDHLSL\n}}}";
            var query = Query(text, text.IndexOf("f()", StringComparison.Ordinal));
            Assert.Equal(ReferenceQueryState.UnresolvedTarget, query.Result.State);
            Assert.Empty(query.Result.References);
            Assert.NotEmpty(query.Rejections);
        }
        [Fact]
        public void OverloadDeclarationDoesNotAcquireOtherOverloadCalls()
        {
            string text = Program("float f(float x){return x;} float f(float x,float y){return y;} float g(){return f(1,2);}");
            int definition = text.IndexOf("f(", StringComparison.Ordinal);
            var query = Query(text, definition);
            Exact(query, definition);
            Assert.Equal(ReferenceQueryState.Partial, query.Result.State);
        }
        [Theory]
        [InlineData("#include \"missing.hlsl\"\nfloat f(float x){return x;}")]
        [InlineData("#if MAYBE\nfloat f(float x){return x;}\n#endif")]
        [InlineData("#define GET x\nfloat f(float x){return GET;}")]
        public void UnsupportedPreprocessingNeverClaimsComplete(string body)
        {
            string text = Program(body);
            Assert.NotEqual(ReferenceQueryState.Complete, Query(text, text.IndexOf("x)", StringComparison.Ordinal)).Result.State);
        }
        [Fact]
        public void SyntheticColdSemanticBenchmarkThirtySamples()
        {
            string text = Program("float f(float x){return x;}");
            int offset = text.IndexOf("x)", StringComparison.Ordinal);
            Query(text, offset); // JIT/parser warmup; every measured query builds fresh semantics.
            var samples = new double[30];
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            for (int i = 0; i < samples.Length; i++)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var query = Query(text, offset);
                Assert.Equal(2, query.Result.References.Count);
                samples[i] = clock.Elapsed.TotalMilliseconds;
            }
            Array.Sort(samples); process.Refresh();
            output.WriteLine($"coldSemantic n=30 p50Ms={samples[14]:F3} p95Ms={samples[28]:F3} maxMs={samples[29]:F3} endWorkingSet={process.WorkingSet64} peakWorkingSet={process.PeakWorkingSet64}; cache=none; process={Environment.Version}; OS={Environment.OSVersion}; CPU={Environment.ProcessorCount}");
        }
        [Fact]
        public void DependencyChangeAndCancellationAreObservable()
        {
            string path = Path.Combine(root, "shared.hlsl"); File.WriteAllText(path, "float v;");
            string text = Program("#include \"shared.hlsl\"\nfloat f(float x){return x;}");
            var result = Query(text, text.IndexOf("x)", StringComparison.Ordinal));
            Assert.True(result.IsCurrent(default));
            File.WriteAllText(path, "float changed;"); Assert.False(result.IsCurrent(default));
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() => Query(text, 0, token: cancelled.Token));
            Assert.Contains("analysisAndPostingsMs", result.Timings.Keys);
        }
    }
}
