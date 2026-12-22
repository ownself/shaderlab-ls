using System;
using System.Collections.Generic;
using System.Threading;
using ShaderLab.Preprocessing;

namespace ShaderLab.LanguageServer.Analysis
{
    internal sealed class IncompleteSignatureCandidate
    {
        internal IncompleteSignatureCandidate(ConditionalOverload overload, PresenceCondition condition) { Overload = overload; Condition = condition; }
        internal ConditionalOverload Overload { get; }
        internal PresenceCondition Condition { get; }
    }
    internal enum SignatureCandidateKind { CompleteCall, IncompleteSlots }
    internal enum SignatureCandidateState { KnownCandidates, NoMatch, Unknown }
    internal sealed class SignatureCandidateResult
    {
        internal SignatureCandidateKind Kind { get; set; }
        internal List<IncompleteSignatureCandidate> IncompleteCandidates { get; } = new List<IncompleteSignatureCandidate>();
        internal SignatureLocationStatus Execution { get; set; }
        internal SignatureCandidateState State { get; set; } = SignatureCandidateState.Unknown;
        internal ArgumentRelationCoverage Coverage { get; set; } = ArgumentRelationCoverage.Unproven;
        internal List<ArgumentApplicabilityFact> Candidates { get; } = new List<ArgumentApplicabilityFact>();
        internal int? ActiveParameter { get; set; }
    }
    internal static class SignatureCandidates
    {
        // Ordinary overlapping overloads are candidates, not member-query ambiguity failures.
        // Unknown argument/target coverage is intentionally not published in this complete-call slice.
        internal static SignatureCandidateResult Query(RoutedHlslEntry entry, string uri, ShaderLab.Text.TextSnapshot source,
            int offset, GuardedCallBudget budget, CancellationToken cancellation)
        {
            budget.Tick();
            var recovery = entry.Analysis.IncompleteSignature;
            if (recovery != null)
            {
                // Recheck original syntax under the whole-query budget, not a fresh recovery allowance.
                var certified = IncompleteSignatureRecovery.Find(recovery.Region, recovery.Regions, budget.Tick);
                if (certified != null && SignatureCallSiteLocator.Validate(recovery.Region.Composition, recovery.Statement, uri, source, budget))
                {
                    var call = recovery.Call;
                    if (SignatureCallSiteLocator.Anchor(recovery.Region.Composition, (ShaderLab.Syntax.Hlsl.HlslToken)call.Elements[1], uri, budget, out var open)
                        && SignatureCallSiteLocator.Anchor(recovery.Region.Composition, (ShaderLab.Syntax.Hlsl.HlslToken)call.Elements[3], uri, budget, out var comma)
                        && SignatureCallSiteLocator.Anchor(recovery.Region.Composition, (ShaderLab.Syntax.Hlsl.HlslToken)call.Elements[4], uri, budget, out var close))
                    {
                        int slot = recovery.Empty && open.SourceParts[0].End <= offset && offset <= comma.SourceParts[0].Start ? 0
                            : comma.SourceParts[0].End <= offset && offset <= close.SourceParts[0].Start ? 1 : -1;
                        if (slot >= 0)
                        {
                            var incomplete = new SignatureCandidateResult { Kind = SignatureCandidateKind.IncompleteSlots, Execution = SignatureLocationStatus.Located };
                            var candidates = ConditionalArgumentInputs.Incomplete(recovery, entry.Conditions, budget, cancellation);
                            if (candidates == null) { return incomplete; }
                            foreach (var candidate in candidates) { budget.Tick(); incomplete.IncompleteCandidates.Add(candidate); }
                            incomplete.Coverage = ArgumentRelationCoverage.Complete;
                            incomplete.State = candidates.Count == 0 ? SignatureCandidateState.NoMatch : SignatureCandidateState.KnownCandidates;
                            incomplete.ActiveParameter = slot; return incomplete;
                        }
                    }
                }
            }
            var result = new SignatureCandidateResult();
            var located = SignatureCallSiteLocator.Locate(entry, uri, source, offset, budget);
            result.Execution = located.Status;
            if (located.Status != SignatureLocationStatus.Located) { return result; }
            int? parameter = null; var staged = new List<ArgumentApplicabilityFact>();
            foreach (var site in located.Sites)
            {
                budget.Tick();
                if (parameter.HasValue && parameter.Value != site.ActiveParameter) { return result; }
                parameter = site.ActiveParameter;
                var relation = ConditionalArgumentInputs.EvaluateShared(entry.Analysis, entry.Conditions, site.Region, site.Call, budget, cancellation);
                if (relation.Execution != ArgumentRelationExecution.Accepted)
                { result.Execution = SignatureLocationStatus.BudgetExceeded; return result; }
                if (relation.Coverage != ArgumentRelationCoverage.Complete) { return result; }
                foreach (var fact in relation.Facts)
                {
                    budget.Tick();
                    if (fact.Kind == ArgumentApplicabilityKind.Unknown) { return result; }
                    if (fact.Kind != ArgumentApplicabilityKind.KnownApplicable) { continue; }
                    budget.Candidate(); staged.Add(fact);
                }
            }
            budget.Tick(); result.Candidates.AddRange(staged); result.Coverage = ArgumentRelationCoverage.Complete;
            result.State = result.Candidates.Count == 0 ? SignatureCandidateState.NoMatch : SignatureCandidateState.KnownCandidates;
            result.ActiveParameter = parameter;
            return result;
        }
    }
}
