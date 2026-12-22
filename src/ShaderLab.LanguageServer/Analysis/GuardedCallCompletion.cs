using System;
using System.Collections.Generic;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.LanguageServer.Analysis
{
    internal sealed partial class GuardedCallMembers
    {
        private GuardedCallMemberResult FinishCompletion(GuardedCallMemberResult result)
        {
            bool unknown = false;
            foreach (var fact in result.Facts)
            {
                budget.Tick();
                if (fact.Kind == CallFactKind.Unknown && Sat(fact.Condition) != false) { unknown = true; }
                if (fact.Kind == CallFactKind.KnownStructureReturn || fact.Kind == CallFactKind.NoMatch)
                { result.UnderstoodCoverage = Or(result.UnderstoodCoverage, fact.Condition); }
            }
            var residual = Sat(And(result.Domain, Not(result.UnderstoodCoverage)));
            result.Coverage = residual == false ? CallCoverage.Complete : residual == true ? CallCoverage.HasGap : CallCoverage.Unproven;
            result.Certainty = unknown ? CallCertainty.ContainsUnknown : CallCertainty.Known;
            return result;
        }
        private void ResolveSelectedReturn(GuardedCallMemberResult result, CallDeclarationRef function, PresenceCondition active, string name, bool completion)
        {
            if (!completion) { ResolveReturn(result, function, active, name); return; }
            var resolver = new ContextualStructureIdentity(entry, conditions, budget.Tick, budget.Fact, cancellation);
            var identities = resolver.Resolve(function, function.Symbol.FunctionSignature!.ReturnType, null, active);
            var containers = new List<(GuardedDeclaration Container, PresenceCondition Active)>();
            var covered = conditions.False;
            foreach (var identity in identities)
            {
                budget.Tick();
                foreach (var container in entry.Declarations)
                {
                    budget.Tick();
                    if (container.Container < 0 || !ReferenceEquals(container.Composition, identity.Identity.Composition)
                        || !ReferenceEquals(container.Symbol, identity.Identity.Symbol)) { continue; }
                    var condition = And(active, And(identity.Condition, And(identity.Identity.Region.Condition, container.Condition)));
                    if (Sat(condition) == false) { continue; }
                    budget.Fact(); containers.Add((container, condition)); covered = Or(covered, condition);
                }
            }
            var missing = And(active, Not(covered));
            if (Sat(missing) != false) { Add(result, CallFactKind.Unknown, missing, function, null, null, CallReason.ReturnType); }
            for (int i = 0; i < containers.Count; i++)
            {
                for (int j = i + 1; j < containers.Count; j++)
                {
                    budget.Tick(); var overlap = And(containers[i].Active, containers[j].Active);
                    if (Sat(overlap) != false) { Add(result, CallFactKind.Unknown, overlap, function, containers[i].Container, null, CallReason.Overlap); }
                }
                var container = containers[i];
                Add(result, CallFactKind.KnownStructureReturn, container.Active, function, container.Container, null, CallReason.Structure);
                foreach (var field in entry.Members)
                {
                    budget.Tick(); if (field.Container != container.Container.Container) { continue; }
                    var condition = And(container.Active, field.Condition);
                    if (Sat(condition) != false) { Add(result, CallFactKind.KnownField, condition, function, container.Container, field, CallReason.Field); }
                }
            }
        }
        // Null is reserved for absent call sites. Recognized but uncertified alternatives are terminal.
        internal static GuardedQueryResult? Complete(GuardedDeclarations entry, PresenceConditions conditions, string uri, int offset,
            string prefix, CancellationToken cancellation, GuardedCallBudget budget)
        {
            var sites = entry.CallSites;
            int probe = prefix.Length == 0 ? offset : offset - 1;
            if (sites?.CompletionIndexStatus == GuardedQueryStatus.BudgetExceeded && HasInvocationAtProbe())
            { return new GuardedQueryResult(GuardedQueryStatus.BudgetExceeded, Array.Empty<GuardedLookupCandidate>(), "Optional completion invocation index work budget exceeded."); }
            bool HasInvocationAtProbe()
            {
                foreach (var region in entry.Regions)
                {
                    budget.Tick();
                    foreach (var mapped in region.Composition.Map)
                    {
                        budget.Tick();
                        foreach (var origin in mapped.Origin.Origins)
                        {
                            budget.Tick(); budget.Tick();
                            if (origin.Call.Uri != uri) { continue; }
                            foreach (var part in origin.Call.SourceParts)
                            {
                                budget.Tick(); budget.Tick();
                                if (part.Start > probe) { continue; }
                                budget.Tick(); if (probe < part.End) { return true; }
                            }
                        }
                    }
                }
                return false;
            }
            if (sites == null || !sites.HasPossible(uri, prefix.Length == 0 ? offset : offset - 1, budget.Tick, completion: true)) { return null; }
            var analyzer = new GuardedCallMembers(entry, conditions, budget, cancellation);
            var staged = new List<GuardedCallMemberResult>(); bool recognized = false, invalid = false, directReceiver = false;
            foreach (var site in sites.Discover(uri, prefix.Length == 0 ? offset : offset - 1, budget, completion: true))
            {
                var member = analyzer.FindMember(site.Region, site.Mapped);
                if (!analyzer.Recognizes(member))
                {
                    budget.Tick();
                    if (member != null && member.Elements.Count == 3 && member.Elements[0] is HlslNode receiver
                        && receiver.Kind == HlslNodeKind.NameExpression) { directReceiver = true; }
                    invalid = true; continue;
                }
                recognized = true;
                var field = (HlslToken)member!.Elements[2]; var dot = (HlslToken)member.Elements[1];
                budget.Tick(); var original = site.Region.Composition.Original(field.Span, budget.Tick);
                if (!original.HasValue || original.Value.Uri != uri
                    || !SignatureCallSiteLocator.Anchor(site.Region.Composition, field, uri, budget, out var fieldOrigin)
                    || !SignatureCallSiteLocator.Anchor(site.Region.Composition, dot, uri, budget, out var dotOrigin)
                    || fieldOrigin.SourceParts.Count != 1 || dotOrigin.SourceParts.Count != 1
                    || fieldOrigin.SourceParts[0].Start > offset || offset > fieldOrigin.SourceParts[0].End
                    || offset - fieldOrigin.SourceParts[0].Start != prefix.Length
                    || !SignatureCallSiteLocator.Validate(site.Region.Composition, member, uri, original.Value.Source, budget))
                { invalid = true; continue; }
                bool matches = true;
                for (int i = 0; i < prefix.Length; i++)
                { budget.Tick(); if (original.Value.Source.Text[fieldOrigin.SourceParts[0].Start + i] != prefix[i]) { matches = false; } }
                if (!matches) { invalid = true; continue; }
                budget.Fact(); staged.Add(analyzer.Analyze(site.Region, member, completion: true));
            }
            if (!recognized) { return null; }
            if (entry.Status == GuardedAnalysisStatus.BudgetExceeded)
            { return new GuardedQueryResult(GuardedQueryStatus.BudgetExceeded, Array.Empty<GuardedLookupCandidate>()); }
            // Mixed direct/call completion remains outside this capability. Preserve the
            // existing whole-consumer Unsupported result; never publish its call-only prefix.
            if (directReceiver) { return new GuardedQueryResult(GuardedQueryStatus.UnsupportedContext, Array.Empty<GuardedLookupCandidate>()); }
            if (invalid || entry.Limitations.Count != 0) { return new GuardedQueryResult(GuardedQueryStatus.UnknownContext, Array.Empty<GuardedLookupCandidate>()); }
            // Return coverage must be complete before prefix filtering or candidate staging.
            foreach (var result in staged)
            { budget.Tick(); if (!result.Publishable) { return new GuardedQueryResult(GuardedQueryStatus.UnknownContext, Array.Empty<GuardedLookupCandidate>()); } }
            var candidates = new List<GuardedLookupCandidate>();
            foreach (var result in staged)
            {
                budget.Tick();
                foreach (var fact in result.Facts)
                {
                    budget.Tick();
                    if (fact.Kind != CallFactKind.KnownField || !fact.Field!.Symbol.Name.StartsWith(prefix, StringComparison.Ordinal)) { continue; }
                    budget.Candidate(); candidates.Add(new GuardedLookupCandidate(fact.Condition, fact.Field.Symbol, fact.Field.Composition));
                }
            }
            return new GuardedQueryResult(candidates.Count == 0 ? GuardedQueryStatus.NoBinding : GuardedQueryStatus.Resolved, candidates.AsReadOnly());
        }
    }
}
