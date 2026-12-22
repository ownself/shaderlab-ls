using System;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.Preprocessing;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed partial class GuardedConditionalCallTests
    {
        private static (DocumentAnalysis Analysis, RoutedHlslEntry Route, int Offset) Capture(string body, bool shader = true)
        {
            string text = shader ? "Shader \"T\" {\nSubShader { Pass {\nHLSLPROGRAM\n" + body + "\nENDHLSL\n} }\n}" : body;
            string uri = new Uri(Path.Combine(Path.GetTempPath(), shader ? "conditional-call.shader" : "conditional-call.hlsl")).AbsoluteUri;
            var store = new DocumentStore(); store.Open(uri, shader ? "shaderlab" : "hlsl", text, 1);
            var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            var route = Assert.Single(analysis.RoutedEntries);
            Assert.Equal(GuardedAnalysisStatus.Accepted, route.Analysis.Status);
            return (analysis, route, text.LastIndexOf(".field", StringComparison.Ordinal) + 2);
        }
        private static GuardedQueryResult Query((DocumentAnalysis Analysis, RoutedHlslEntry Route, int Offset) fixture)
        { return GuardedLookup.Query(fixture.Route.Analysis, fixture.Route.Conditions, fixture.Analysis.Document.Uri, fixture.Offset); }
        private static void AssertTerminal((DocumentAnalysis Analysis, RoutedHlslEntry Route, int Offset) fixture, GuardedQueryStatus status)
        {
            var query = Query(fixture); Assert.Equal(status, query.Status); Assert.Empty(query.Candidates);
            Assert.Empty(HlslFeatureProvider.Definitions(fixture.Analysis, fixture.Offset));
            Assert.Null(HlslFeatureProvider.Hover(fixture.Analysis, fixture.Offset));
            Assert.False(fixture.Route.CompatibilityAttempted);
        }
        [Fact]
        public void ActualShaderProviderPublishesExactConditionalFieldOriginsWithoutCompatibility()
        {
            var f = Capture("struct Left { float field; };\nstruct Right { int field; };\n#if defined(FEATURE)\nLeft make();\n#else\nRight make();\n#endif\nfloat use() { return make().field; }");
            var query = Query(f); Assert.Equal(GuardedQueryStatus.Resolved, query.Status); Assert.Equal(2, query.Candidates.Count);
            Assert.False(f.Route.Conditions.IsSatisfiable(f.Route.Conditions.And(query.Candidates[0].Condition, query.Candidates[1].Condition), maximumAtoms: 32));
            Assert.False(f.Route.Conditions.IsSatisfiable(f.Route.Conditions.Not(f.Route.Conditions.Or(query.Candidates[0].Condition, query.Candidates[1].Condition)), maximumAtoms: 32));
            var locations = HlslFeatureProvider.Definitions(f.Analysis, f.Offset).Select(l => (l.Uri, l.Range.Start.Line, l.Range.Start.Character, l.Range.End.Line, l.Range.End.Character)).OrderBy(l => l).ToArray();
            Assert.Equal(new[] { (f.Analysis.Document.Uri, 3, 20, 3, 25), (f.Analysis.Document.Uri, 4, 19, 4, 24) }, locations);
            var hover = HlslFeatureProvider.Hover(f.Analysis, f.Offset); Assert.NotNull(hover);
            // Highlight the original queried field, never synthetic coordinates.
            var expectedHoverRange = ShaderLab.LanguageServer.Protocol.LspRange.From(f.Analysis.Source, new ShaderLab.Text.TextSpan(f.Offset - 1, 5));
            Assert.Equal((expectedHoverRange.Start.Line, expectedHoverRange.Start.Character, expectedHoverRange.End.Line, expectedHoverRange.End.Character), (hover.Range.Start.Line, hover.Range.Start.Character, hover.Range.End.Line, hover.Range.End.Character));
            Assert.Equal("markdown", hover.Contents.Kind);
            var hoverLines = hover.Contents.Value.Split('\n')
                .Where(line => !string.IsNullOrEmpty(line) && !line.StartsWith("```", StringComparison.Ordinal))
                .OrderBy(s => s, StringComparer.Ordinal).ToArray();
            Assert.Equal(new[] { "Conditional declaration analysis; variant not selected.", "Field float field", "Field int field" }, hoverLines);
            Assert.False(f.Route.CompatibilityAttempted);
            var facts = Analyze(f).Facts.Where(x => x.Kind == CallFactKind.KnownField).ToArray();
            Assert.Equal(2, facts.Length); Assert.NotSame(facts[0].Function!.Composition, facts[1].Function!.Composition);
            Assert.NotSame(facts[0].Container, facts[1].Container); Assert.NotSame(facts[0].Field!.Composition, facts[0].Container!.Composition);
        }
        private static GuardedCallMemberResult Analyze((DocumentAnalysis Analysis, RoutedHlslEntry Route, int Offset) f)
        {
            var budget = new GuardedCallBudget(CancellationToken.None);
            var analyzer = new GuardedCallMembers(f.Route.Analysis, f.Route.Conditions, budget, CancellationToken.None);
            foreach (var region in f.Route.Analysis.Regions)
            {
                foreach (int mapped in region.Composition.Offsets(f.Analysis.Document.Uri, f.Offset))
                {
                    var site = analyzer.FindMember(region, mapped);
                    if (analyzer.Recognizes(site)) { return analyzer.Analyze(region, site!); }
                }
            }
            throw new InvalidOperationException("Fixture has no bounded call member site.");
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void UnknownReturnAlternativeNeverPublishesKnownPrefixInEitherOrder(bool reverse)
        {
            string first = reverse ? "Missing" : "S", second = reverse ? "S" : "Missing";
            var f = Capture("struct S {float field;};\n#if FEATURE\n" + first + " make();\n#else\n" + second + " make();\n#endif\nfloat use(){return make().field;}");
            var facts = Analyze(f); Assert.Equal(CallCertainty.ContainsUnknown, facts.Certainty);
            Assert.Contains(facts.Facts, x => x.Kind == CallFactKind.KnownField);
            Assert.Contains(facts.Facts, x => x.Kind == CallFactKind.Unknown);
            AssertTerminal(f, GuardedQueryStatus.UnknownContext);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void OverlappingZeroArityFunctionsAreTerminalInEitherOrder(bool reverse)
        {
            var f = Capture("struct A {float field;};\nstruct B {int field;};\n" + (reverse ? "B make();\nA make();" : "A make();\nB make();") + "\nfloat use(){return make().field;}");
            Assert.Contains(Analyze(f).Facts, x => x.Kind == CallFactKind.Unknown && x.Reason == CallReason.Overlap);
            AssertTerminal(f, GuardedQueryStatus.UnknownContext);
        }
        [Theory]
        [InlineData("struct S {float field;};\nS make();\nfloat use(){float make; return make().field;}")]
        [InlineData("S make();\nstruct S {float field;};\nfloat use(){return make().field;}")]
        [InlineData("struct S {float field;};\nfloat use(){return make().field;}\nS make();")]
        [InlineData("#if FEATURE\nstruct S {float field;};\n#endif\nS make();\nfloat use(){return make().field;}")]
        public void ShadowingFutureDeclarationsAndMissingReturnCoverageCannotExposeOuterFields(string body)
        { AssertTerminal(Capture(body), GuardedQueryStatus.UnknownContext); }
        [Fact]
        public void ReturnTypeUsesFunctionDeclarationContextNotCallerLocalStruct()
        {
            var f = Capture("struct S {float field;};\nS make();\nfloat use(){struct S {int other;}; return make().field;}");
            Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status);
            var location = Assert.Single(HlslFeatureProvider.Definitions(f.Analysis, f.Offset));
            Assert.Equal(3, location.Range.Start.Line); Assert.Equal(16, location.Range.Start.Character);
            Assert.Contains("Field float field", HlslFeatureProvider.Hover(f.Analysis, f.Offset)!.Contents.Value);
            Assert.False(f.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void KnownMissingFieldsAreUnderstoodRatherThanUnknown(bool allMissing)
        {
            var f = Capture("#if FEATURE\nstruct S {float " + (allMissing ? "other" : "field") + ";};\n#else\nstruct S {int other;};\n#endif\nS make();\nfloat field;\nfloat use(){return make().field;}");
            var result = Analyze(f); Assert.Equal(CallCoverage.Complete, result.Coverage); Assert.NotEqual(CallCertainty.ContainsUnknown, result.Certainty);
            Assert.Contains(result.Facts, x => x.Kind == CallFactKind.NoMatch && x.Reason == CallReason.MissingField);
            if (allMissing) { AssertTerminal(f, GuardedQueryStatus.NoBinding); }
            else
            {
                Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status);
                Assert.Single(HlslFeatureProvider.Definitions(f.Analysis, f.Offset));
                Assert.Contains("Field float field", HlslFeatureProvider.Hover(f.Analysis, f.Offset)!.Contents.Value);
                Assert.False(f.Route.CompatibilityAttempted);
            }
        }
        [Fact]
        public void CompleteNonzeroArityIsInapplicableAndDoesNotPoisonConditionalFunctions()
        {
            var f = Capture("struct A {float field;};\nstruct B {int field;};\nA make(float x);\n#if FEATURE\nA make();\n#else\nB make();\n#endif\nfloat use(){return make().field;}");
            Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status); Assert.Equal(2, HlslFeatureProvider.Definitions(f.Analysis, f.Offset).Count);
            Assert.False(f.Route.CompatibilityAttempted);
            AssertTerminal(Capture("struct A {float field;};\nA make(float x);\nfloat use(){return make().field;}"), GuardedQueryStatus.NoBinding);
        }
        [Fact]
        public void IncompleteSignatureIsNotEliminatedByApparentArity()
        {
            AssertTerminal(Capture("struct A {float field;};\nA make(float x[2]);\nfloat use(){return make().field;}"), GuardedQueryStatus.NoBinding);
            var f = Capture("struct A {float field;};\nA make(float2 x[2]);\nfloat use(){return make().field;}");
            Assert.Equal(GuardedAnalysisStatus.Incomplete, Analyze(f).Execution);
            AssertTerminal(f, GuardedQueryStatus.UnknownContext);
        }
        [Fact]
        public void ConditionalFieldFactsPreserveFieldCompositions()
        {
            var f = Capture("struct S {\n#if FEATURE\nfloat field;\n#else\nint field;\n#endif\n};\nS make();\nfloat use(){return make().field;}");
            Assert.Equal(GuardedQueryStatus.Resolved, Query(f).Status);
            var fields = Analyze(f).Facts.Where(x => x.Kind == CallFactKind.KnownField).ToArray(); Assert.Equal(2, fields.Length);
            Assert.Same(fields[0].Container, fields[1].Container); Assert.NotSame(fields[0].Field!.Composition, fields[1].Field!.Composition);
            Assert.Equal(2, HlslFeatureProvider.Definitions(f.Analysis, f.Offset).Count); Assert.False(f.Route.CompatibilityAttempted);
        }
        [Theory]
        [InlineData(1, 512, 128)]
        [InlineData(100000, 1, 128)]
        [InlineData(100000, 512, 1)]
        public void QueryResourceFailuresDiscardEveryStagedCandidate(int work, int facts, int candidates)
        {
            var f = Capture("struct S {\n#if FEATURE\nfloat field;\n#else\nint field;\n#endif\n};\nS make();\nfloat use(){return make().field;}");
            var result = GuardedLookup.QueryCore(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, f.Offset, CancellationToken.None, new GuardedCallBudget(CancellationToken.None, work, facts, candidates));
            Assert.Equal(GuardedQueryStatus.BudgetExceeded, result.Status); Assert.Empty(result.Candidates);
        }
        [Fact]
        public void UnrelatedDirectNameDoesNotConsumeConditionalCallBudgetOrWalkItsSyntaxTree()
        {
            var f = Capture("float value;\nfloat use(){return " + string.Concat(Enumerable.Repeat("1+", 2000)) + "value;}");
            int offset = f.Analysis.Source.Text.LastIndexOf("value", StringComparison.Ordinal);
            var result = GuardedLookup.QueryCore(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, offset, CancellationToken.None, new GuardedCallBudget(CancellationToken.None, 1));
            Assert.Equal(GuardedQueryStatus.Resolved, result.Status); Assert.Single(result.Candidates);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MixedDirectAndCallReceiverIsTerminalWithoutCompatibility(bool reverse)
        {
            string first = reverse ? "make()" : "input", second = reverse ? "input" : "make()";
            var f = Capture("#if FEATURE\n#define RECEIVER " + first + "\n#else\n#define RECEIVER " + second + "\n#endif\nstruct S {float field;}; S make(); float use(S input){return RECEIVER.field;}", false);
            // The call-only helper knows its own alternative; publication additionally
            // vetoes the direct receiver expansion, which this bounded rule cannot certify.
            Assert.True(Analyze(f).Publishable);
            AssertTerminal(f, GuardedQueryStatus.UnknownContext);
        }
        [Fact]
        public void SourceSiteDiscoveryStopsOnItsSharedBudgetBeforeEnumeratingCandidates()
        {
            var f = Capture("struct S {float field;};\nS make();\nfloat use(){return make().field;}");
            var index = f.Route.Analysis.CallSites!;
            Assert.True(index.HasPossible(f.Analysis.Document.Uri, f.Offset, CancellationToken.None));
            using var discovery = index.Discover(f.Analysis.Document.Uri, f.Offset, new GuardedCallBudget(CancellationToken.None, 1)).GetEnumerator();
            Assert.Throws<GuardedQueryBudgetException>(() => discovery.MoveNext());
            Assert.Throws<GuardedCallSites.BuildBudgetException>(() => GuardedCallSites.Build(f.Route.Analysis.Regions, CancellationToken.None, 1));
        }
        [Fact]
        public void SourceSiteIndexPreservesEveryMappedReceiverAlternative()
        {
            var f = Capture("#if FEATURE\n#define RECEIVER input\n#else\n#define RECEIVER make()\n#endif\nstruct S {float field;}; S make(); float use(S input){return RECEIVER.field;}", false);
            var index = f.Route.Analysis.CallSites!;
            var indexed = index.Discover(f.Analysis.Document.Uri, f.Offset, new GuardedCallBudget(CancellationToken.None)).Select(s => (s.Region.Composition, s.Mapped)).ToArray();
            var mapped = f.Route.Analysis.Regions.SelectMany(r => r.Composition.Offsets(f.Analysis.Document.Uri, f.Offset).Select(o => (r.Composition, o))).ToArray();
            // Fixture cursor lies inside the token; the site index stores its start.
            Assert.Equal(mapped.Length, indexed.Length);
            Assert.Equal(2, indexed.Length);
            Assert.All(mapped, m => Assert.Single(indexed, site => ReferenceEquals(m.Composition, site.Composition)));
            AssertTerminal(f, GuardedQueryStatus.UnknownContext);
        }
        [Fact]
        public void GrowingSourceSiteRootsMatchLinearMappingInReverseRegionOrder()
        {
            var f = Capture("#if FEATURE\n#define RECEIVER input\n#else\n#define RECEIVER make()\n#endif\nstruct S {float field;}; S make(); float use(S input){return RECEIVER.field;}", false);
            var regions = f.Route.Analysis.Regions.Reverse().ToArray();
            var index = GuardedCallSites.Build(regions, CancellationToken.None);
            for (int offset = 0; offset <= f.Analysis.Document.Snapshot.Length + 1; offset++)
            {
                var actual = index.Discover(f.Analysis.Document.Uri, offset, new GuardedCallBudget(CancellationToken.None)).Select(s => (s.Region.Composition, s.Mapped)).ToArray();
                var expected = regions.SelectMany(r => r.Composition.Map.Where(m => m.Origin.Uri == f.Analysis.Document.Uri && m.Origin.SourceParts.Any(p => p.Start <= offset && offset < p.End)).Select(m => (r.Composition, m.Span.Start))).ToArray();
                Assert.Equal(expected.Length, actual.Length);
                Assert.All(expected, e => Assert.Contains(e, actual));
            }
        }
        [Fact]
        public void QueryCancellationPropagates()
        {
            var f = Capture("struct S {float field;};\nS make();\nfloat use(){return make().field;}");
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => GuardedLookup.Query(f.Route.Analysis, f.Route.Conditions, f.Analysis.Document.Uri, f.Offset, cancellation.Token));
        }
        [Fact]
        public void SatUnknownReturnCoverageIsNotComplete()
        {
            string predicate = string.Join(" || ", Enumerable.Range(0, 33).Select(i => "defined(F" + i + ")"));
            var f = Capture("#if " + predicate + "\nstruct S {float field;};\n#endif\nS make();\nfloat use(){return make().field;}");
            var container = Assert.Single(f.Route.Analysis.Declarations, d => d.Symbol.Name == "S");
            Assert.Null(f.Route.Conditions.IsSatisfiable(f.Route.Conditions.Not(container.Condition), maximumAtoms: 32));
            AssertTerminal(f, GuardedQueryStatus.UnknownContext);
        }
    }
}
