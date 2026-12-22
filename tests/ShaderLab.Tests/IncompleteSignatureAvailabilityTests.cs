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
    public sealed class IncompleteSignatureAvailabilityTests
    {
        private static DocumentAnalysis Analyze(string text)
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "signature-availability.hlsl")).AbsoluteUri;
            var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
            var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store),
                new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            return analysis;
        }

        private static PresenceCondition UnknownDomain(PresenceConditions conditions)
        {
            var domain = conditions.False;
            for (int i = 0; i < 33; i++) { domain = conditions.Or(domain, conditions.Atom("availability-" + i)); }
            Assert.Null(conditions.IsSatisfiable(domain, CancellationToken.None, 32));
            return domain;
        }

        // Preserve parsed symbols/bindings and syntax, replacing only region conditions
        // within one fresh arena to isolate symbolic availability from preprocessing.
        private static IncompleteSignatureData WithDomain(IncompleteSignatureData original,
            PresenceCondition domain, PresenceCondition declarationCondition)
        {
            var use = new GuardedRegionAnalysis(original.Region.Ordinal, domain,
                original.Region.IncludeInstance, original.Region.Composition);
            var regions = original.Regions.Select(region => ReferenceEquals(region, original.Region) ? use :
                new GuardedRegionAnalysis(region.Ordinal, declarationCondition, region.IncludeInstance, region.Composition)).ToArray();
            return new IncompleteSignatureData(regions, use, original.Statement, original.Call, original.Function);
        }

        [Theory]
        [InlineData("", 3)]
        [InlineData("1", 3)]
        [InlineData("1.0", 1)]
        public void IncompleteRetainsFiniteRuleCandidatesUnderUnknownAvailability(string prefix, int count)
        {
            var analysis = Analyze("float f(int a,int b); float f(int c,int d,int e); " +
                "float f(float a,int b); float use(){return f(" + prefix + ",);}");
            var original = Assert.Single(analysis.RoutedEntries).Analysis.IncompleteSignature!;
            Assert.NotNull(original);
            var conditions = new PresenceConditions(); var domain = UnknownDomain(conditions);
            var data = WithDomain(original, domain, domain);
            Assert.Same(conditions.False, conditions.And(domain, conditions.Not(domain)));
            var candidates = ConditionalArgumentInputs.Incomplete(data, conditions,
                new GuardedCallBudget(CancellationToken.None), CancellationToken.None);
            Assert.NotNull(candidates); Assert.Equal(count, candidates.Count);
            Assert.All(candidates, candidate => {
                Assert.Same(domain, candidate.Condition);
                Assert.True(candidate.Overload.Declaration!.Symbol.FunctionSignature!.IsComplete);
            });
        }

        [Fact]
        public void FixedArrayEmptySlotsRetainCandidateAndCompleteCoverageUnderUnknownAvailability()
        {
            var analysis = Analyze("float f(int a[2],int b); float use(){return f(,);}");
            var route = Assert.Single(analysis.RoutedEntries);
            var original = route.Analysis.IncompleteSignature!;
            Assert.NotNull(original);
            var conditions = new PresenceConditions(); var domain = UnknownDomain(conditions);
            var candidates = ConditionalArgumentInputs.Incomplete(WithDomain(original, domain, domain), conditions,
                new GuardedCallBudget(CancellationToken.None), CancellationToken.None);
            Assert.NotNull(candidates);
            var candidate = Assert.Single(candidates);
            Assert.Same(domain, candidate.Condition);
            Assert.True(candidate.Overload.Symbol.FunctionSignature!.IsComplete);
            Assert.Null(conditions.IsSatisfiable(candidate.Condition, CancellationToken.None, 32));

            string predicate = string.Join(" || ", Enumerable.Range(0, 33).Select(i => "defined(ARRAY_AVAILABILITY_" + i + ")"));
            string text = "#if " + predicate + "\nfloat f(int a[2],int b); float use(){return f(,);}\n#endif\n";
            var conditional = Analyze(text); var conditionalRoute = Assert.Single(conditional.RoutedEntries);
            var recovery = conditionalRoute.Analysis.IncompleteSignature!;
            Assert.NotNull(recovery);
            Assert.Null(conditionalRoute.Conditions.IsSatisfiable(recovery.Region.Condition, CancellationToken.None, 32));
            var query = SignatureCandidates.Query(conditionalRoute, conditional.Document.Uri, conditional.Source, text.LastIndexOf(',') + 1,
                new GuardedCallBudget(CancellationToken.None), CancellationToken.None);
            Assert.Equal(SignatureCandidateState.KnownCandidates, query.State);
            Assert.Equal(ArgumentRelationCoverage.Complete, query.Coverage);
            Assert.Same(recovery.Region.Condition, Assert.Single(query.IncompleteCandidates).Condition);
            bool compatibilityBefore = conditionalRoute.CompatibilityAttempted;
            var help = SignatureHelpProvider.Build(conditional, text.LastIndexOf(',') + 1)!;
            Assert.NotNull(help);
            Assert.Equal("int[2] a", Assert.Single(help.Signatures).Parameters[0].Label);
            Assert.Null(help.ActiveSignature);
            Assert.Contains("empty slots are not applicability evidence", help.Signatures[0].Documentation);
            Assert.Equal(compatibilityBefore, conditionalRoute.CompatibilityAttempted);
        }

        [Fact]
        public void VectorPrefixRetainsSymbolicAvailabilityWithoutClaimingFinalApplicability()
        {
            string predicate = string.Join(" || ", Enumerable.Range(0, 33).Select(i => "defined(VECTOR_AVAILABILITY_" + i + ")"));
            string text = "#if " + predicate + "\nfloat f(float2 a,int b); int f(in float2 other,int b); float f(int3 a,int b); float2 v; float use(){return f(v,);}\n#endif\n";
            var analysis = Analyze(text); var route = Assert.Single(analysis.RoutedEntries);
            var recovery = route.Analysis.IncompleteSignature!; Assert.NotNull(recovery);
            Assert.Null(route.Conditions.IsSatisfiable(recovery.Region.Condition, CancellationToken.None, 32));
            var help = SignatureHelpProvider.Build(analysis, text.LastIndexOf(',') + 1)!;
            Assert.NotNull(help); Assert.Equal(2, help.Signatures.Count);
            Assert.Null(help.ActiveSignature); Assert.Equal(1, help.ActiveParameter);
            Assert.All(help.Signatures, signature => Assert.Contains("empty slots are not applicability evidence", signature.Documentation));
            Assert.False(route.CompatibilityAttempted);
            string bad = text.Replace("in float2 other", "out float2 other", StringComparison.Ordinal);
            Assert.Null(SignatureHelpProvider.Build(Analyze(bad), bad.LastIndexOf(',') + 1));
        }
        [Fact]
        public void IncompleteUnknownResidualCoverageStillRejects()
        {
            var analysis = Analyze("float f(int a,int b); float use(){return f(,);}");
            var original = Assert.Single(analysis.RoutedEntries).Analysis.IncompleteSignature!;
            Assert.NotNull(original);
            var conditions = new PresenceConditions(); var domain = UnknownDomain(conditions);
            var available = conditions.And(domain, conditions.Atom("only-some-variants"));
            var residual = conditions.And(domain, conditions.Not(available));
            Assert.Null(conditions.IsSatisfiable(residual, CancellationToken.None, 32));
            Assert.Null(ConditionalArgumentInputs.Incomplete(WithDomain(original, domain, available),
                conditions, new GuardedCallBudget(CancellationToken.None), CancellationToken.None));
        }

        [Theory]
        [InlineData("float use(){int f; return f(,);}")]
        [InlineData("float f(int a,int b){return f(,);}")]
        [InlineData("float f(int a[2][3],int b); float use(){return f(,);}")]
        [InlineData("float f(int a,int b); float use(){bool x; return f(x,);}")]
        [InlineData("float f(int a,int b); float use(){return f(missing,);}")]
        public void IncompleteUnknownAvailabilityDoesNotExcuseUnsupportedTargetsOrTypes(string text)
        {
            var original = Assert.Single(Analyze(text).RoutedEntries).Analysis.IncompleteSignature!;
            Assert.NotNull(original);
            var conditions = new PresenceConditions(); var domain = UnknownDomain(conditions);
            Assert.Null(ConditionalArgumentInputs.Incomplete(WithDomain(original, domain, domain),
                conditions, new GuardedCallBudget(CancellationToken.None), CancellationToken.None));
        }

        [Theory]
        [InlineData("", 3)]
        [InlineData("1", 3)]
        [InlineData("1.0", 1)]
        public void ProviderPublishesConditionalCandidatesWithoutSelectingVariant(string prefix, int count)
        {
            string predicate = string.Join(" || ", Enumerable.Range(0, 33).Select(i => "defined(AVAILABILITY_" + i + ")"));
            string text = "#if " + predicate + "\nfloat f(int a,int b); float f(int c,int d,int e); " +
                "float f(float a,int b); float use(){return f(" + prefix + ",);}\n#endif\n";
            var analysis = Analyze(text); var route = Assert.Single(analysis.RoutedEntries);
            var recovery = route.Analysis.IncompleteSignature!; Assert.NotNull(recovery);
            Assert.Null(route.Conditions.IsSatisfiable(recovery.Region.Condition, CancellationToken.None, 32));
            var status = route.Analysis.Status; bool compatibility = route.CompatibilityAttempted;
            Assert.Equal(prefix.Length == 0 ? GuardedAnalysisStatus.Unsupported : GuardedAnalysisStatus.Accepted, status);
            int offset = text.LastIndexOf(',') + 1;
            var query = SignatureCandidates.Query(route, analysis.Document.Uri, analysis.Source, offset,
                new GuardedCallBudget(CancellationToken.None), CancellationToken.None);
            Assert.Equal(SignatureCandidateState.KnownCandidates, query.State);
            Assert.Equal(ArgumentRelationCoverage.Complete, query.Coverage);
            Assert.Equal(count, query.IncompleteCandidates.Count);
            Assert.All(query.IncompleteCandidates, candidate => Assert.Same(recovery.Region.Condition, candidate.Condition));
            var help = SignatureHelpProvider.Build(analysis, offset)!;
            Assert.NotNull(help); Assert.Equal(count, help.Signatures.Count);
            Assert.Null(help.ActiveSignature); Assert.Equal(1, help.ActiveParameter);
            Assert.All(help.Signatures, signature => {
                Assert.Contains("empty slots are not applicability evidence", signature.Documentation);
                Assert.Contains("entry-local applicability condition #", signature.Documentation);
            });
            Assert.Equal(status, route.Analysis.Status);
            Assert.Equal(compatibility, route.CompatibilityAttempted);
        }
    }
}
