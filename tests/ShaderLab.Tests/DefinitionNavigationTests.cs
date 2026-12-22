using System;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.Preprocessing;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class DefinitionNavigationTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "definition-projection-" + Guid.NewGuid().ToString("N"));
        private readonly DocumentStore documents = new DocumentStore();
        public DefinitionNavigationTests() { Directory.CreateDirectory(root); }
        private (DocumentAnalysis Host, RoutedHlslEntry Route, string Text) Capture(string text, int maximumFiles = 256)
        {
            string uri = new Uri(Path.Combine(root, "host.hlsl")).AbsoluteUri;
            if (documents.Get(uri) != null) { documents.Close(uri); } documents.Open(uri, "hlsl", text, 1);
            var host = new DocumentAnalysis(documents.Get(uri)!);
            var route = new RoutedHlslEntry(new TextSpan(0, text.Length), new[] { host.Hlsl!.Lex.Source }, uri, new WorkspaceFileProvider(documents), new IncludeConfiguration(root), new DependencySnapshot(new WorkspaceFileProvider(documents), maximumFiles), host.Source, CancellationToken.None);
            host.RoutedEntries.Add(route); return (host, route, text);
        }
        private static DefinitionNavigationResult Query((DocumentAnalysis Host, RoutedHlslEntry Route, string Text) f, string name)
            => DefinitionNavigation.Query(f.Route, f.Host.Document.Uri, f.Text.LastIndexOf(name, StringComparison.Ordinal));
        [Theory]
        [InlineData("#if 0", GuardedAnalysisStatus.Accepted, 0)]
        [InlineData("#if P", GuardedAnalysisStatus.DependencyFailure, 1)]
        [InlineData("#if 1", GuardedAnalysisStatus.DependencyFailure, 1)]
        public void GapStatusAndCleanDomainAreExplicit(string guard, GuardedAnalysisStatus expected, int gaps)
        {
            var f = Capture("float external();\n" + guard + "\n#include \"missing.hlsl\"\n#endif\nfloat use(){return external();}");
            Assert.Equal(expected, f.Route.Analysis.Status); Assert.Equal(gaps, f.Route.Preprocessing.DependencyGaps.Count);
            if (guard == "#if P")
            {
                Assert.Equal(DefinitionNavigationStatus.PartialKnown, Query(f, "external").Status);
                Assert.Equal(GuardedQueryStatus.UnknownContext, GuardedLookup.Query(f.Route.Analysis, f.Route.Conditions, f.Host.Document.Uri, 1).Status);
                Assert.Empty(f.Host.GuardedEntries); Assert.Null(f.Host.Guarded); Assert.Empty(f.Host.Composed);
            }
            if (guard == "#if 1") { Assert.Empty(Query(f, "external").Candidates); }
        }
        [Fact]
        public void GapNeverResurrectsAcrossElseEndifSegmentsOrMacroWrites()
        {
            var f = Capture("#define OLD before\n#if P\n#include \"missing.hlsl\"\n#define OLD stale\n#else\n#define CLEAN 1\n#endif\n#if NEW_GUARD\nfloat branch;\n#endif\n#define OLD float after;\nOLD");
            var result = Query(f, "OLD"); Assert.Empty(result.Candidates); // Macro spelling capability withdrawn.
            var arena = f.Route.Conditions; var gap = f.Route.Preprocessing.DependencyGaps.Single().Condition;
            Assert.All(result.Candidates, c => Assert.False(arena.IsSatisfiable(arena.And(c.Condition, gap), maximumAtoms: 32)));
            foreach (var fragment in f.Route.Preprocessing.Output.Fragments.Where(x => x.Tokens.Any(t => t.Text == "OLD")))
            { Assert.False(arena.IsSatisfiable(arena.And(fragment.Condition, gap), maximumAtoms: 32)); }
        }
        [Fact]
        public void NestedAndMultipleGapsAccumulateAndEarlierBracesProjectOut()
        {
            File.WriteAllText(Path.Combine(root, "nested.hlsl"), "#if Q\n#include \"absent.hlsl\"\n#endif");
            var f = Capture("#if P\n{\n#include \"missing.hlsl\"\n#endif\n#include \"nested.hlsl\"\nfloat value;\nfloat use(){return value;}");
            Assert.Equal(2, f.Route.Preprocessing.DependencyGaps.Count);
            Assert.Equal(GuardedAnalysisStatus.Accepted, f.Route.DefinitionProjection(CancellationToken.None)!.Status);
            Assert.Equal(DefinitionNavigationStatus.PartialKnown, Query(f, "value").Status);
        }
        [Theory]
        [InlineData("#define EMPTY\nEMPTY", "EMPTY")]
        [InlineData("#define TARGET 1\n#define ALIAS TARGET\nALIAS", "ALIAS")]
        [InlineData("#define FUNC(x) x\nFUNC(1)", "FUNC")]
        public void MacroSpellingCapabilitiesAreExplicitlyDeferred(string text, string name)
        {
            var f = Capture(text); var result = Query(f, name);
            Assert.Equal(DefinitionNavigationStatus.NoCertifiedLocation, result.Status);
            Assert.Empty(result.Candidates);
        }
        [Fact]
        public void HistoricalMacroSpellingNavigationIsDeferred()
        {
            var f = Capture("#define NAME first\nNAME\n#undef NAME\nNAME\n#define NAME last\nNAME");
            int firstUse = f.Text.IndexOf("\nNAME", StringComparison.Ordinal) + 1;
            var early = DefinitionNavigation.Query(f.Route, f.Host.Document.Uri, firstUse);
            Assert.Empty(early.Candidates);
            int undefUse = f.Text.IndexOf("\nNAME", firstUse + 1, StringComparison.Ordinal) + 1;
            Assert.Empty(DefinitionNavigation.Query(f.Route, f.Host.Document.Uri, undefUse).Candidates);
            Assert.Empty(Query(f, "NAME").Candidates);
        }
        [Theory]
        [InlineData("#define F(x) x\nF", "F")]
        [InlineData("#define X 1\n// X", "X")]
        [InlineData("#define X 1\n\"X\"", "X")]
        [InlineData("#define X 1\n#define OTHER X", "X")]
        [InlineData("#define F(x) x\nF\n#if P\n(1)\n#endif", "F")]
        public void NonInvocationsAndNonPhysicalSitesAreDeclined(string text, string name)
        { var f = Capture(text); Assert.Empty(Query(f, name).Candidates); }
        [Fact]
        public void AtomicWorkFailureCancellationAndTypedDependencyBudget()
        {
            var f = Capture("float external();\n#if P\n#include \"missing.hlsl\"\n#endif\nfloat use(){return external();}");
            int offset = f.Text.LastIndexOf("external", StringComparison.Ordinal);
            var exhausted = DefinitionNavigation.QueryCore(f.Route, f.Host.Document.Uri, offset, CancellationToken.None, 2);
            Assert.Equal(DefinitionNavigationStatus.BudgetExceeded, exhausted.Status); Assert.Empty(exhausted.Candidates);
            Assert.Throws<OperationCanceledException>(() => DefinitionNavigation.Query(f.Route, f.Host.Document.Uri, offset, new CancellationToken(true)));
            var budget = Capture("#if P\n#include \"one.hlsl\"\n#endif\n#include \"two.hlsl\"", maximumFiles: 1);
            Assert.Single(budget.Route.Preprocessing.DependencyGaps);
            Assert.Equal(GuardedAnalysisStatus.BudgetExceeded, budget.Route.Analysis.Status);
            Assert.False(budget.Route.Preprocessing.HasDefinitionProjection);
            Assert.Empty(Query(budget, "two").Candidates);
        }
        [Fact]
        public void MissingFileAppearanceInvalidatesExistingReadSet()
        {
            var provider = new WorkspaceFileProvider(documents); var snapshot = new DependencySnapshot(provider);
            var uri = new Uri(Path.Combine(root, "host.hlsl")).AbsoluteUri;
            var result = GuardedEntry.Build(HlslSource.FromDocument(new TextSnapshot("#if P\n#include \"missing.hlsl\"\n#endif", 1)), uri, provider, new IncludeConfiguration(root), dependencies: snapshot);
            Assert.Single(result.Preprocessing.DependencyGaps); Assert.True(snapshot.IsCurrent());
            File.WriteAllText(Path.Combine(root, "missing.hlsl"), "float restored;"); Assert.False(snapshot.IsCurrent());
        }
        [Fact]
        public void UnsupportedAfterGapRetainsCauseButCannotPublishEvenMacroResults()
        {
            var f = Capture("#define EMPTY\n#if P\n#include \"missing.hlsl\"\n#endif\n#pragma require unsupported\nEMPTY");
            Assert.Equal(GuardedAnalysisStatus.DependencyFailure, f.Route.Analysis.Status);
            Assert.Equal(GuardedAnalysisStatus.Unsupported, f.Route.Preprocessing.ProjectionStatus);
            Assert.False(f.Route.Preprocessing.HasDefinitionProjection);
            Assert.Empty(Query(f, "EMPTY").Candidates);
        }
        [Fact]
        public void ConditionalMacroSpellingNavigationIsDeferred()
        {
            var f = Capture("#if P\n#define M 1\n#else\n#define M 2\n#endif\nM");
            Assert.Empty(Query(f, "M").Candidates);
        }
        [Fact]
        public void SharedSitesAreNotNewPartialNavigationAndCompleteFeaturesSeeNoProjection()
        {
            string text = "Shader \"T\" { HLSLINCLUDE\n#define EMPTY\n#if P\n#include \"missing.hlsl\"\n#endif\nEMPTY\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat use;\nENDHLSL\n} } }";
            string uri = new Uri(Path.Combine(root, "host.shader")).AbsoluteUri; documents.Open(uri, "shaderlab", text, 1);
            var host = new DocumentAnalysis(documents.Get(uri)!);
            EntryDependencies.Capture(host, new WorkspaceFileProvider(documents), new IncludeConfiguration(root), CancellationToken.None);
            Assert.Empty(host.GuardedEntries); Assert.Empty(host.Composed); Assert.Null(host.Guarded);
            Assert.Empty(HlslFeatureProvider.Definitions(host, text.LastIndexOf("EMPTY", StringComparison.Ordinal)));
            Assert.All(host.RoutedEntries, route => Assert.Equal(GuardedAnalysisStatus.DependencyFailure, route.Analysis.Status));
        }
        [Fact]
        public void TypedResolverDistinguishesAbsenceCorruptionAndResourceLimits()
        {
            var provider = new WorkspaceFileProvider(documents); var resolver = new IncludeResolver(provider); var config = new IncludeConfiguration(root);
            string main = Path.Combine(root, "main.hlsl");
            Assert.Equal(IncludeFailureKind.Unavailable, resolver.Resolve(main, "missing.hlsl", false, config).FailureKind);
            Directory.CreateDirectory(Path.Combine(root, "Packages")); File.WriteAllText(Path.Combine(root, "Packages", "manifest.json"), "invalid");
            Assert.Equal(IncludeFailureKind.Error, resolver.Resolve(main, "Packages/test/a.hlsl", false, config).FailureKind);
            File.WriteAllText(Path.Combine(root, "large.hlsl"), "12345");
            Assert.Equal(IncludeFailureKind.ResourceLimit, new IncludeResolver(new WorkspaceFileProvider(documents, 4)).Resolve(main, "large.hlsl", false, config).FailureKind);
        }
        [Fact]
        public void SolverUnknownNeverCertifiesMacroLocation()
        {
            string predicate = string.Join(" && ", Enumerable.Range(0, 33).Select(i => "defined(P" + i + ")"));
            var f = Capture("#if " + predicate + "\n#define EMPTY\nEMPTY\n#endif");
            Assert.Empty(Query(f, "EMPTY").Candidates);
        }
        [Fact]
        public void MacroSpellingAcrossIncludeInstancesIsDeferred()
        {
            File.WriteAllText(Path.Combine(root, "macros.hlsl"), "#define EMPTY\n");
            var f = Capture("#if P\n#include \"macros.hlsl\"\n#else\n#include \"macros.hlsl\"\n#endif\nEMPTY");
            Assert.Empty(Query(f, "EMPTY").Candidates);
        }
        [Fact]
        public void LaterSegmentsCannotRestoreQuarantinedDomains()
        {
            string uri = new Uri(Path.Combine(root, "segments.hlsl")).AbsoluteUri;
            string first = "#if P\n#include \"missing.hlsl\"\n#endif\n", second = "#define EMPTY\nEMPTY";
            var snapshot = new TextSnapshot(first + second, 1);
            var guarded = GuardedEntry.BuildSegments(new[] { new HlslSource(snapshot, new TextSpan(0, first.Length)), new HlslSource(snapshot, new TextSpan(first.Length, second.Length)) }, uri, new WorkspaceFileProvider(documents), new IncludeConfiguration(root));
            var pp = guarded.Preprocessing; Assert.Equal(GuardedAnalysisStatus.DependencyFailure, pp.Status);
            foreach (var fragment in pp.Output.Fragments) { Assert.False(pp.Conditions.IsSatisfiable(pp.Conditions.And(fragment.Condition, pp.DependencyGaps.Single().Condition), maximumAtoms: 32)); }
        }
        [Fact]
        public void Utf16MacroNameAndGeneratedPasteNavigationRemainDeferred()
        {
            var f = Capture("// 😀\n#define EMPTY\nEMPTY");
            Assert.Empty(Query(f, "EMPTY").Candidates);
            var pasted = Capture("#define JOIN(a,b) a ## b\n#define EMPTY\nJOIN(EMP,TY)");
            Assert.Empty(Query(pasted, "EMP").Candidates);
        }
        [Fact]
        public void CandidateCapDoesNotPublishAnyPrefix()
        {
            string declarations = string.Join("\n", Enumerable.Repeat("float overloaded();", 129));
            var f = Capture(declarations + "\n#if P\n#include \"missing.hlsl\"\n#endif\nfloat use(){return overloaded();}");
            var result = Query(f, "overloaded");
            Assert.Equal(DefinitionNavigationStatus.BudgetExceeded, result.Status); Assert.Empty(result.Candidates);
        }
        [Theory]
        [InlineData("#define F(x) x\n#define DISCARD(x)\nDISCARD(F(1))", "F")]
        [InlineData("#define X 1\n#define STRINGIFY(x) #x\nSTRINGIFY(X)", "X")]
        [InlineData("#define X 1\n#define JOIN(a,b) a ## b\nfloat Xfoo;\nfloat use(){return JOIN(X,foo);}", "X")]
        [InlineData("#define F(x) x\n#define DISCARD(x)\n#define ALIAS DISCARD\nALIAS(F(1))", "F")]
        [InlineData("#define X 1\n#define KEEP(x) x\n#define DISCARD(x)\nKEEP(DISCARD(X))", "X")]
        [InlineData("#define X 1\nUNKNOWN(X)", "X")]
        [InlineData("#define X 1\n#define DISCARD(x)\n#define OPEN DISCARD(\nOPEN X)", "X")]
        [InlineData("#define X 1\n#define DISCARD(x)\n#define OPEN DISCARD(\nOPEN\n#if P\nX)\n#endif", "X")]
        public void MacroArgumentsNeverCertifySuppressedOrAmbiguousPhysicalSpellings(string text, string name)
        {
            var fixture = Capture(text);
            var result = Query(fixture, name);
            Assert.Equal(DefinitionNavigationStatus.NoCertifiedLocation, result.Status);
            Assert.Empty(result.Candidates);
            Assert.Empty(HlslFeatureProvider.Definitions(fixture.Host, fixture.Text.LastIndexOf(name, StringComparison.Ordinal)));
        }
        [Fact]
        public void ExplicitlyUndefinedOrdinaryCallDoesNotEnableDeferredMacroNavigation()
        {
            var fixture = Capture("#define X 1\n#undef ordinary\nfloat ordinary(float value);\nfloat use(){return ordinary(X);}");
            var result = Query(fixture, "X");
            Assert.Equal(DefinitionNavigationStatus.NoCertifiedLocation, result.Status);
            Assert.Empty(result.Candidates);
        }
        [Theory]
        [InlineData("#define X 1\nfloat ordinary(float value);\nfloat use(){return ordinary(X);}")]
        [InlineData("#define X 1\n#define DISCARD(x)\nDISCARD(\n#if P\nX\n#endif\n)")]
        [InlineData("#define X 1\n#define DISCARD(x)\nDISCARD\n#if P\n(X)\n#endif")]
        [InlineData("#define X 1\n#define DISCARD(x)\n#if P\nDISCARD(\n#endif\n#if Q\nX\n#endif\n)")]
        public void UncoveredCallsAndSplitInvocationContextsAreNotCertificates(string text)
        {
            var fixture = Capture(text);
            var result = Query(fixture, "X");
            Assert.Equal(DefinitionNavigationStatus.NoCertifiedLocation, result.Status);
            Assert.Empty(result.Candidates);
            Assert.Empty(HlslFeatureProvider.Definitions(fixture.Host, fixture.Text.LastIndexOf("X", StringComparison.Ordinal)));
            Assert.InRange(result.Work, 1, 100000);
        }
        [Fact]
        public void DifferentIncludeInstanceCannotHideAnInvocationOpener()
        {
            File.WriteAllText(Path.Combine(root, "open.hlsl"), "DISCARD(");
            var fixture = Capture("#define X 1\n#define DISCARD(x)\n#include \"open.hlsl\"\nX\n)");
            var result = Query(fixture, "X");
            Assert.Equal(DefinitionNavigationStatus.NoCertifiedLocation, result.Status);
            Assert.Empty(result.Candidates);
            Assert.InRange(result.Work, 1, 100000);
        }
        [Fact]
        public void PartialFunctionLocationRetainsExactUtf16AndCertifiedCoverage()
        {
            var fixture = Capture("// 😀\nfloat external();\n#if P\n#include \"missing.hlsl\"\n#endif\nfloat use(){return external();}");
            var result = Query(fixture, "external");
            Assert.Equal(DefinitionNavigationStatus.PartialKnown, result.Status);
            var candidate = Assert.Single(result.Candidates);
            Assert.Equal((1, 6, 1, 14), (candidate.Location.Range.Start.Line, candidate.Location.Range.Start.Character, candidate.Location.Range.End.Line, candidate.Location.Range.End.Character));
            var arena = fixture.Route.Conditions;
            Assert.True(arena.IsSatisfiable(candidate.Condition, maximumAtoms: 32));
            Assert.False(arena.IsSatisfiable(arena.And(candidate.Condition, result.GapDomain), maximumAtoms: 32));
            Assert.InRange(result.Work, 2, 100000);
        }
        [Fact]
        public void AcceptedFunctionDefinitionsContinueThroughExistingFeaturePath()
        {
            var fixture = Capture("float external();\nfloat use(){return external();}");
            var offset = fixture.Text.LastIndexOf("external", StringComparison.Ordinal);
            Assert.Empty(Query(fixture, "external").Candidates);
            Assert.Single(HlslFeatureProvider.Definitions(fixture.Host, offset));
        }
        [Theory]
        [InlineData("0", GuardedAnalysisStatus.Accepted, 0)]
        [InlineData("1", GuardedAnalysisStatus.ConditionalFailure, 0)]
        [InlineData("defined(P)", GuardedAnalysisStatus.ConditionalFailure, 1)]
        public void CompilerErrorOnlyExcludesItsActiveDomain(string predicate, GuardedAnalysisStatus status, int locations)
        {
            var f = Capture("// 😀\nfloat external();\n#if " + predicate + "\n#error unsupported api\n#define DEAD 1\n#else\nfloat survivor;\n#endif\nfloat use(){return external();}");
            Assert.Equal(status, f.Route.Preprocessing.Status);
            Assert.Equal(locations, Query(f, "external").Locations.Count);
            if (status == GuardedAnalysisStatus.Accepted) { Assert.Empty(f.Route.Preprocessing.Failures); return; }
            var failure = Assert.Single(f.Route.Preprocessing.Failures);
            Assert.Equal(ConditionalFailureKind.CompilerError, failure.Kind);
            Assert.Equal("unsupported api", failure.Message);
            Assert.Equal(f.Host.Document.Uri, failure.Uri);
            Assert.StartsWith("#error", f.Text.Substring(failure.Span.Start, failure.Span.Length));
            Assert.Empty(f.Route.Preprocessing.Macros.Get("DEAD"));
            Assert.Empty(f.Host.GuardedEntries); Assert.Empty(f.Host.Composed);
            Assert.Empty(f.Route.Compatibility(CancellationToken.None));
            Assert.False(f.Route.CompatibilityAttempted);
            foreach (var c in Query(f, "external").Candidates)
            { Assert.False(f.Route.Conditions.IsSatisfiable(f.Route.Conditions.And(c.Condition, failure.Condition), maximumAtoms: 32)); }
        }
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void MixedFailuresRetainTypedCausesInEitherOrder(bool errorFirst)
        {
            string error = "#if defined(E)\n#error compiler stop\n#endif\n", dependency = "#if defined(D)\n#include \"missing.hlsl\"\n#endif\n";
            var f = Capture("float external();\n" + (errorFirst ? error + dependency : dependency + error) + "float use(){return external();}");
            Assert.Equal(GuardedAnalysisStatus.ConditionalFailure, f.Route.Preprocessing.Status);
            Assert.Equal(2, f.Route.Preprocessing.Failures.Count);
            Assert.Single(f.Route.Preprocessing.DependencyGaps);
            Assert.Equal(DefinitionNavigationStatus.PartialKnown, Query(f, "external").Status);
        }
        [Fact]
        public void NestedErrorProjectsEarlierBracesAndNeverRestoresFailedWorld()
        {
            File.WriteAllText(Path.Combine(root, "nested.hlsl"), "#if defined(P)\n{\n#if defined(Q)\n#error nested\n#else\n#error alternate\n#endif\n#endif\n");
            var f = Capture("#include \"nested.hlsl\"\nfloat external();\n#if defined(P)\n#error still dead\n#else\nfloat alive;\n#endif\nfloat use(){return external();}");
            Assert.All(f.Route.Preprocessing.Failures.Where(x => x.Message == "still dead"), x => Assert.False(f.Route.Conditions.IsSatisfiable(x.Condition, maximumAtoms: 32)));
            Assert.Equal(GuardedAnalysisStatus.Accepted, f.Route.DefinitionProjection(CancellationToken.None)!.Status);
            Assert.Equal(DefinitionNavigationStatus.PartialKnown, Query(f, "external").Status);
        }
        [Fact]
        public void LaterUnsupportedAndResourcesInvalidateErrorProjection()
        {
            var unsupported = Capture("#if defined(E)\n#error stop\n#endif\n#pragma require unsupported\nfloat value;");
            Assert.Equal(GuardedAnalysisStatus.ConditionalFailure, unsupported.Route.Preprocessing.Status);
            Assert.Equal(GuardedAnalysisStatus.Unsupported, unsupported.Route.Preprocessing.ProjectionStatus);
            Assert.False(unsupported.Route.Preprocessing.HasDefinitionProjection);
            var resource = Capture("#if defined(E)\n#error stop\n#endif\n#if defined(D)\n#include \"one.hlsl\"\n#endif\n#include \"two.hlsl\"", maximumFiles: 1);
            Assert.Equal(GuardedAnalysisStatus.BudgetExceeded, resource.Route.Preprocessing.Status);
            Assert.False(resource.Route.Preprocessing.HasDefinitionProjection);
        }
        [Theory]
        [InlineData("ifdef FLAG", true)]
        [InlineData("ifdef FLAG // trailing comment", true)]
        [InlineData("ifdef FLAG /* FAKE_IDENTIFIER */", true)]
        [InlineData("ifdef /* before */ FLAG /* after */", true)]
        [InlineData("ifdef FL\\\nAG // spliced operand", true)]
        [InlineData("ifndef FLAG // trailing comment", false)]
        [InlineData("if defined(FLAG) // trailing comment", true)]
        public void GuardedDefinedOperandsUseWrittenTokensBeforeExpansion(string directive, bool error)
        {
            var f = Capture("#define FLAG REPLACEMENT\n#if defined(OUTER)\n#" + directive + "\n#error selected\n#endif\n#endif\nfloat external();\nfloat use(){return external();}");
            Assert.Equal(error ? GuardedAnalysisStatus.ConditionalFailure : GuardedAnalysisStatus.Accepted, f.Route.Preprocessing.Status);
            if (error) { Assert.Equal(DefinitionNavigationStatus.PartialKnown, Query(f, "external").Status); }
            else { Assert.Empty(f.Route.Preprocessing.Failures); }
        }
        [Theory]
        [InlineData("ifdef FLAG extra // comment")]
        [InlineData("ifndef // missing")]
        [InlineData("ifdef /* FAKE_IDENTIFIER */")]
        [InlineData("ifdef // FAKE_IDENTIFIER")]
        [InlineData("if defined(FLAG // missing close")]
        [InlineData("if defined(1)")]
        public void MalformedGuardedDefinedOperandsRemainUnsupported(string directive)
        {
            var f = Capture("#" + directive + "\nfloat value;\n#endif");
            Assert.Equal(GuardedAnalysisStatus.Unsupported, f.Route.Preprocessing.Status);
            Assert.False(f.Route.Preprocessing.HasDefinitionProjection);
        }
        [Fact]
        public void ErrorProjectionWorkFailureAndCancellationPublishNothing()
        {
            var f = Capture("float external();\n#if defined(E)\n#error stop\n#endif\nfloat use(){return external();}");
            int offset = f.Text.LastIndexOf("external", StringComparison.Ordinal);
            var exhausted = DefinitionNavigation.QueryCore(f.Route, f.Host.Document.Uri, offset, CancellationToken.None, 2);
            Assert.Equal(DefinitionNavigationStatus.BudgetExceeded, exhausted.Status); Assert.Empty(exhausted.Candidates);
            Assert.Throws<OperationCanceledException>(() => f.Route.DefinitionProjection(new CancellationToken(true)));
            Assert.Throws<OperationCanceledException>(() => DefinitionNavigation.Query(f.Route, f.Host.Document.Uri, offset, new CancellationToken(true)));
            Assert.Equal(DefinitionNavigationStatus.PartialKnown, Query(f, "external").Status);
        }
        [Fact]
        public void ErrorDomainStaysExcludedAcrossSourceSegments()
        {
            string first = "#if defined(E)\n#error stop\n#endif\n", second = "#define LATER 1\nfloat later;";
            var source = new TextSnapshot(first + second, 1);
            var pp = GuardedPreprocessor.ProcessSegments(new[] { new HlslSource(source, new TextSpan(0, first.Length)), new HlslSource(source, new TextSpan(first.Length, second.Length)) }, "file:///segments.hlsl");
            var failure = Assert.Single(pp.Failures);
            Assert.All(pp.Output.Fragments, fragment => Assert.False(pp.Conditions.IsSatisfiable(pp.Conditions.And(fragment.Condition, failure.Condition), maximumAtoms: 32)));
            Assert.All(pp.Macros.Get("LATER"), binding => Assert.False(pp.Conditions.IsSatisfiable(pp.Conditions.And(binding.Condition, failure.Condition), maximumAtoms: 32)));
        }
        [Fact]
        public void ErrorMessageIsBoundedAndUnknownSatNeverCertifies()
        {
            string predicate = string.Join(" && ", Enumerable.Range(0, 33).Select(i => "defined(P" + i + ")"));
            var f = Capture("float external();\n#if " + predicate + "\n#error " + new string('x', 2000) + "\n#endif\nfloat use(){return external();}");
            Assert.Equal(1024, Assert.Single(f.Route.Preprocessing.Failures).Message.Length);
            Assert.Empty(Query(f, "external").Candidates);
        }
        public void Dispose() { Directory.Delete(root, true); }
    }
}
