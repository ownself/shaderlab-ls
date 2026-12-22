using System;
using System.IO;
using System.Linq;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Preprocessing;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class ProgramParseBudgetTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "program-parse-budget-" + Guid.NewGuid());
        public ProgramParseBudgetTests() { Directory.CreateDirectory(root); }
        public void Dispose() { Directory.Delete(root, true); }
        [Fact]
        public void BoundaryCountsIncludeRepeatedStructShells()
        {
            const string text = "struct S { float a; float b; }; float later;";
            var host = new TextSnapshot(text, 1);
            var provider = new WorkspaceFileProvider(new DocumentStore());
            var snapshot = new DependencySnapshot(provider);
            var input = GuardedEntry.Build(HlslSource.FromDocument(host), "file:///test.hlsl", provider, new IncludeConfiguration(root, analysisVariant: EditorAnalysisVariant.Editor)).Preprocessing;
            var failed = GuardedDeclarations.BuildStructuralCore(input, snapshot, "file:///test.hlsl", host, default, 23);
            Assert.Equal(GuardedAnalysisStatus.BudgetExceeded, failed.Status);
            Assert.Contains("consumed=21, requested=3, limit=23, uniqueStructureTokens=13, regions=3", Assert.Single(failed.Limitations));
            Assert.Empty(failed.Declarations);
            Assert.Equal(GuardedAnalysisStatus.Accepted, GuardedDeclarations.BuildStructuralCore(input, snapshot, "file:///test.hlsl", host, default, 24).Status);
        }
        [Theory]
        [InlineData(false, 2800)]
        [InlineData(true, 2800)]
        [InlineData(false, 6000)]
        public void SmallOwnerLargeDependencyClosureUsesIndependentProgramParseBudget(bool arrays, int globals)
        {
            // Many small declarations: no large function/initializer site sidecar is needed.
            string header = (arrays ? string.Concat(Enumerable.Range(0, 5).Select(i => "float constant" + i + "[850]={" + string.Join(",", Enumerable.Repeat("1", 850)) + "};\n")) :
                string.Concat(Enumerable.Range(0, globals).Select(i => "float constant" + i + ";\n"))) + "float helper(){return 1;}\n";
            string headerPath = Path.Combine(root, "shared.hlsl"); File.WriteAllText(headerPath, header);
            const string text = "#include \"shared.hlsl\"\nfloat later(){return helper();}\n";
            string uri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri;
            var documents = new DocumentStore(); documents.Open(uri, "hlsl", text, 1);
            var provider = new WorkspaceFileProvider(documents);
            var file = provider.Read(new Uri(uri).LocalPath)!;
            var analysis = new DocumentAnalysis(documents.Get(uri)!);
            var configuration = new IncludeConfiguration(root, analysisVariant: EditorAnalysisVariant.Editor);
            var details = new ReferenceRejectionDetails();
            var snapshot = new DependencySnapshot(provider);
            var guarded = GuardedEntry.Build(HlslSource.FromDocument(file.Snapshot), uri, provider, configuration, dependencies: snapshot);
            var declarations = GuardedDeclarations.BuildStructuralCore(guarded.Preprocessing, snapshot, uri, file.Snapshot, default, 200000, maximumCallSiteWork: OnDemandReferenceIndex.MaximumSourceSiteWork);
            Assert.Equal(GuardedAnalysisStatus.Accepted, declarations.Status);
            if (globals == 2800) { Assert.Equal(arrays ? 129423 : 167290, declarations.CallSites!.WorkCount); }
            else { Assert.InRange(declarations.CallSites!.WorkCount, 300001, OnDemandReferenceIndex.MaximumSourceSiteWork); }
            Assert.Throws<GuardedCallSites.BuildBudgetException>(() => GuardedCallSites.Build(declarations.Regions, default, declarations.CallSites!.WorkCount - 1));
            Assert.Equal(declarations.CallSites!.WorkCount, GuardedCallSites.Build(declarations.Regions, default, declarations.CallSites.WorkCount).WorkCount);
            Assert.Equal(declarations.CallSites.WorkCount, declarations.MeasureSourceSiteWork());
            Assert.Throws<ArgumentOutOfRangeException>(() => declarations.MeasureSourceSiteWork(maximumWork: 16000001));
            Assert.Throws<OperationCanceledException>(() => declarations.MeasureSourceSiteWork(new System.Threading.CancellationToken(true)));
            var postings = RoutedReferencePostings.Build(file, analysis, provider, configuration, new DependencySnapshot(provider), _ => { }, default,
                maximumTokens: 8192, maximumCallSiteWork: OnDemandReferenceIndex.MaximumSourceSiteWork, rejectionDetails: details).ToArray();
            Assert.True(postings.Length > 0, string.Join(";", details.Items.Select(d => d.Reason)));
            var helper = postings.Where(p => p.Symbol.Name == "helper").Select(p => (p.Site.Uri, p.Site.Span.Start, p.Site.Span.Length)).OrderBy(p => p.Uri).ToArray();
            var expected = new[] { (new Uri(headerPath).AbsoluteUri, header.IndexOf("helper", StringComparison.Ordinal), 6), (uri, text.IndexOf("helper", StringComparison.Ordinal), 6) };
            Assert.Equal(expected.OrderBy(p => p.Item1), helper);
            var limited = new ReferenceRejectionDetails();
            Assert.Empty(RoutedReferencePostings.Build(file, analysis, provider, configuration, new DependencySnapshot(provider), _ => { }, default,
                maximumTokens: 8192, maximumCallSiteWork: OnDemandReferenceIndex.MaximumSourceSiteWork, rejectionDetails: limited, maximumProgramParseTokens: 8192));
            Assert.Contains(limited.Items, d => d.Reason.Contains("limit=8192", StringComparison.Ordinal));
            Assert.Contains(limited.Items, d => d.Reason.Contains(arrays ? "uniqueStructureTokens=8560, regions=7" : "uniqueStructureTokens=" + (globals * 3 + 20) + ", regions=" + (globals + 2), StringComparison.Ordinal));
        }
    }
}
