using System;
using System.Collections.Generic;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.LanguageServer.Analysis
{
    internal enum CallFactKind { KnownStructureReturn, KnownField, NoMatch, Unknown }
    internal enum CallCoverage { Complete, HasGap, Unproven }
    internal enum CallCertainty { Known, Ambiguous, ContainsUnknown }
    internal enum CallReason { Structure, Field, MissingField, ZeroArity, MissingCallee, NonCallable, MissingSignature, ReturnType, Overlap, Arguments }
    internal sealed class CallDeclarationRef
    {
        internal CallDeclarationRef(GuardedRegionAnalysis region, HlslSymbol symbol) { Region = region; Symbol = symbol; }
        internal GuardedRegionAnalysis Region { get; }
        internal HlslSymbol Symbol { get; }
        internal ComposedHlsl Composition => Region.Composition;
    }
    internal sealed class GuardedCallFact
    {
        internal GuardedCallFact(CallFactKind kind, PresenceCondition condition, CallDeclarationRef? function, GuardedDeclaration? container, GuardedAggregateMember? field, CallReason reason)
        { Kind = kind; Condition = condition; Function = function; Container = container; Field = field; Reason = reason; }
        internal CallFactKind Kind { get; }
        internal PresenceCondition Condition { get; }
        internal CallDeclarationRef? Function { get; }
        internal GuardedDeclaration? Container { get; }
        internal GuardedAggregateMember? Field { get; }
        internal CallReason Reason { get; }
    }
    internal sealed class GuardedCallMemberResult
    {
        internal GuardedAnalysisStatus Execution { get; set; } = GuardedAnalysisStatus.Accepted;
        internal List<GuardedCallFact> Facts { get; } = new List<GuardedCallFact>();
        internal PresenceCondition Domain { get; set; } = null!;
        internal PresenceCondition UnderstoodCoverage { get; set; } = null!;
        internal CallCoverage Coverage { get; set; }
        internal CallCertainty Certainty { get; set; }
        internal bool Publishable => Execution == GuardedAnalysisStatus.Accepted && Coverage == CallCoverage.Complete && Certainty != CallCertainty.ContainsUnknown;
    }
    // One instance spans mapped-token search, syntax, facts, SAT and publication. No persistent facts.
    internal sealed class GuardedCallBudget
    {
        private readonly CancellationToken cancellation;
        private readonly int workLimit, factLimit, candidateLimit;
        private int work, facts, candidates;
        private readonly Action<int>? checkpoint;
        private readonly bool preflightWorkLimit;
        internal int Work => work;
        internal int Facts => facts;
        internal int Candidates => candidates;
        internal GuardedCallBudget(CancellationToken cancellation, int workLimit = 100000, int factLimit = 512, int candidateLimit = 128, Action<int>? checkpoint = null, bool preflightWorkLimit = false)
        { this.cancellation = cancellation; this.workLimit = workLimit; this.factLimit = factLimit; this.candidateLimit = candidateLimit; this.checkpoint = checkpoint; this.preflightWorkLimit = preflightWorkLimit; }
        internal void Tick()
        {
            cancellation.ThrowIfCancellationRequested();
            // Standalone relations report completed work; production retains its existing
            // attempted-tick accounting. Both modes reject the first over-limit operation.
            if (preflightWorkLimit && work >= workLimit) { throw new GuardedQueryBudgetException("Conditional call work budget exceeded."); }
            if (++work > workLimit) { throw new GuardedQueryBudgetException("Conditional call work budget exceeded."); }
            checkpoint?.Invoke(work); cancellation.ThrowIfCancellationRequested();
        }
        internal void Fact() { Tick(); if (++facts > factLimit) { throw new GuardedQueryBudgetException("Conditional call intermediate fact budget exceeded."); } }
        internal void Candidate() { Tick(); if (++candidates > candidateLimit) { throw new GuardedQueryBudgetException("Conditional call candidate budget exceeded."); } }
    }
    internal sealed partial class GuardedCallMembers
    {
        private readonly GuardedDeclarations entry;
        private readonly PresenceConditions conditions;
        private readonly GuardedCallBudget budget;
        private readonly CancellationToken cancellation;
        internal GuardedCallMembers(GuardedDeclarations entry, PresenceConditions conditions, GuardedCallBudget budget, CancellationToken cancellation)
        { this.entry = entry; this.conditions = conditions; this.budget = budget; this.cancellation = cancellation; }
        private PresenceCondition And(PresenceCondition a, PresenceCondition b) { budget.Tick(); return conditions.And(a, b); }
        private PresenceCondition Or(PresenceCondition a, PresenceCondition b) { budget.Tick(); return conditions.Or(a, b); }
        private PresenceCondition Not(PresenceCondition a) { budget.Tick(); return conditions.Not(a); }
        private bool? Sat(PresenceCondition a) { budget.Tick(); return conditions.IsSatisfiable(a, cancellation, 32); }
        private void Add(GuardedCallMemberResult result, CallFactKind kind, PresenceCondition active, CallDeclarationRef? function, GuardedDeclaration? container, GuardedAggregateMember? field, CallReason reason)
        { budget.Fact(); result.Facts.Add(new GuardedCallFact(kind, active, function, container, field, reason)); }
        internal HlslNode? FindMember(GuardedRegionAnalysis region, int mapped)
        {
            var pending = new Stack<HlslNode>(); pending.Push(region.Composition.Semantics.Parse.Root);
            while (pending.Count != 0)
            {
                budget.Tick(); var node = pending.Pop();
                foreach (var element in node.Elements)
                {
                    budget.Tick();
                    if (element is HlslNode child) { pending.Push(child); }
                    else if (node.Kind == HlslNodeKind.MemberExpression && element is HlslToken token && token.Kind == HlslTokenKind.Identifier && token.Span.Start <= mapped && mapped < token.Span.End) { return node; }
                }
            }
            return null;
        }
        internal bool Recognizes(HlslNode? member)
        {
            budget.Tick();
            if (member == null || member.Elements.Count != 3 || !(member.Elements[0] is HlslNode call)) { return false; }
            return ConditionalArgumentInputs.CompleteCall(call, budget.Tick, out _, out _)
                && member.Elements[1] is HlslToken dot && dot.Text == "." && !dot.IsMissing
                && member.Elements[2] is HlslToken field && field.Kind == HlslTokenKind.Identifier && !field.IsMissing;
        }

        internal GuardedCallMemberResult Analyze(GuardedRegionAnalysis use, HlslNode member, bool completion = false)
        {
            var result = new GuardedCallMemberResult { Domain = use.Condition, UnderstoodCoverage = conditions.False };
            if (entry.Status != GuardedAnalysisStatus.Accepted) { result.Execution = entry.Status; return result; }
            var call = (HlslNode)member.Elements[0]; var name = (HlslNode)call.Elements[0];
            var identifier = (HlslToken)name.Elements[0]; var fieldName = ((HlslToken)member.Elements[2]).Text;
            if (call.Elements.Count != 3) { return AnalyzeArguments(use, call, fieldName, result, completion); }
            HlslBinding? binding = null;
            foreach (var b in use.Composition.Semantics.Bindings) { budget.Tick(); if (b.Span.Equals(identifier.Span)) { binding = b; break; } }
            var callees = new List<CallDeclarationRef>(); bool local = false;
            if (binding != null)
            {
                foreach (var symbol in binding.Candidates) { budget.Tick(); if (!ReferenceEquals(symbol.Scope, use.Composition.Semantics.RootScope)) { local = true; } }
                foreach (var symbol in binding.Candidates)
                { budget.Tick(); if (!local || !ReferenceEquals(symbol.Scope, use.Composition.Semantics.RootScope)) { budget.Fact(); callees.Add(new CallDeclarationRef(use, symbol)); } }
            }
            if (!local && binding != null && (binding.Candidates.Count != 0 || binding.Reason == "Unresolved name"))
            {
                foreach (var region in entry.Regions)
                {
                    budget.Tick(); if (region.Ordinal >= use.Ordinal) { continue; }
                    foreach (var symbol in region.Composition.Semantics.RootScope.Symbols)
                    { budget.Tick(); if (symbol.Name == identifier.Text) { budget.Fact(); callees.Add(new CallDeclarationRef(region, symbol)); } }
                }
            }
            var established = conditions.False; var applicable = new List<(CallDeclarationRef Function, PresenceCondition Active)>();
            foreach (var callee in callees)
            {
                budget.Tick(); var active = And(use.Condition, callee.Region.Condition); if (Sat(active) == false) { continue; }
                established = Or(established, active);
                var signature = callee.Symbol.FunctionSignature;
                if (callee.Symbol.Kind != HlslSymbolKind.Function || signature == null)
                { Add(result, CallFactKind.Unknown, active, callee, null, null, signature == null ? CallReason.MissingSignature : CallReason.NonCallable); continue; }
                if (!signature.IsComplete) { result.Execution = GuardedAnalysisStatus.Incomplete; return result; }
                if (signature.Parameters.Count != 0) { Add(result, CallFactKind.NoMatch, active, callee, null, null, CallReason.ZeroArity); continue; }
                budget.Fact(); applicable.Add((callee, active));
            }
            var missing = And(use.Condition, Not(established));
            if (Sat(missing) != false) { Add(result, CallFactKind.Unknown, missing, null, null, null, CallReason.MissingCallee); }
            for (int i = 0; i < applicable.Count; i++)
            {
                for (int j = i + 1; j < applicable.Count; j++)
                {
                    budget.Tick(); var overlap = And(applicable[i].Active, applicable[j].Active);
                    if (Sat(overlap) != false) { Add(result, CallFactKind.Unknown, overlap, applicable[i].Function, null, null, CallReason.Overlap); }
                }
            }
            foreach (var function in applicable) { ResolveSelectedReturn(result, function.Function, function.Active, fieldName, completion); }
            return completion ? FinishCompletion(result) : Finish(result);
        }
        private GuardedCallMemberResult AnalyzeArguments(GuardedRegionAnalysis use, HlslNode call, string fieldName, GuardedCallMemberResult result, bool completion)
        {
            var relation = ConditionalArgumentInputs.EvaluateShared(entry, conditions, use, call, budget, cancellation);
            // Missing/recursive targets can produce aggregate Unknown with no relation facts.
            if (relation.Coverage != ArgumentRelationCoverage.Complete)
            { Add(result, CallFactKind.Unknown, use.Condition, null, null, null, CallReason.MissingCallee); }
            var applicable = new List<ArgumentApplicabilityFact>();
            foreach (var fact in relation.Facts)
            {
                budget.Tick();
                var function = fact.Overload.Declaration!;
                if (fact.Kind == ArgumentApplicabilityKind.NoMatch)
                { Add(result, CallFactKind.NoMatch, fact.Condition, function, null, null, CallReason.Arguments); }
                else if (fact.Kind == ArgumentApplicabilityKind.Unknown)
                { Add(result, CallFactKind.Unknown, fact.Condition, function, null, null, CallReason.Arguments); }
                else { budget.Fact(); applicable.Add(fact); }
            }
            for (int i = 0; i < applicable.Count; i++)
            {
                for (int j = i + 1; j < applicable.Count; j++)
                {
                    budget.Tick(); var overlap = And(applicable[i].Condition, applicable[j].Condition);
                    if (Sat(overlap) != false)
                    { Add(result, CallFactKind.Unknown, overlap, applicable[i].Overload.Declaration, null, null, CallReason.Overlap); }
                }
            }
            foreach (var fact in applicable)
            { budget.Tick(); ResolveSelectedReturn(result, fact.Overload.Declaration!, fact.Condition, fieldName, completion); }
            return completion ? FinishCompletion(result) : Finish(result);
        }
        private GuardedCallMemberResult Finish(GuardedCallMemberResult result)
        {
            bool unknown = false; int fields = 0;
            foreach (var fact in result.Facts)
            {
                budget.Tick();
                if (fact.Kind == CallFactKind.Unknown && Sat(fact.Condition) != false) { unknown = true; }
                if (fact.Kind == CallFactKind.KnownField || fact.Kind == CallFactKind.NoMatch) { result.UnderstoodCoverage = Or(result.UnderstoodCoverage, fact.Condition); }
                if (fact.Kind == CallFactKind.KnownField) { fields++; }
            }
            var residual = Sat(And(result.Domain, Not(result.UnderstoodCoverage)));
            result.Coverage = residual == false ? CallCoverage.Complete : residual == true ? CallCoverage.HasGap : CallCoverage.Unproven;
            result.Certainty = unknown ? CallCertainty.ContainsUnknown : fields > 1 ? CallCertainty.Ambiguous : CallCertainty.Known;
            return result;
        }
        private void ResolveReturn(GuardedCallMemberResult result, CallDeclarationRef function, PresenceCondition active, string name)
        {
            var type = function.Symbol.FunctionSignature!.ReturnType;
            var containers = new List<(GuardedDeclaration Container, PresenceCondition Active)>(); var covered = conditions.False;
            var slot = entry.DeclaredTypes?.Resolve(function.Region.Composition, function.Symbol, function.Region.Ordinal,
                function.Region.IncludeInstance, active, () => budget.Tick(), cancellation);
            if (slot != null)
            {
                foreach (var edge in slot.Edges)
                { budget.Fact(); containers.Add((edge.Target, edge.Condition)); covered = Or(covered, edge.Condition); }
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
                var container = containers[i]; Add(result, CallFactKind.KnownStructureReturn, container.Active, function, container.Container, null, CallReason.Structure);
                var fields = conditions.False;
                foreach (var field in entry.Members)
                {
                    budget.Tick(); if (field.Container != container.Container.Container || field.Symbol.Name != name) { continue; }
                    var f = And(container.Active, field.Condition); if (Sat(f) == false) { continue; }
                    Add(result, CallFactKind.KnownField, f, function, container.Container, field, CallReason.Field); fields = Or(fields, f);
                }
                var absent = And(container.Active, Not(fields));
                if (Sat(absent) != false) { Add(result, CallFactKind.NoMatch, absent, function, container.Container, null, CallReason.MissingField); }
            }
        }
        // Null means no recognized site: leave every existing direct-name member guard unchanged.
        internal static GuardedQueryResult? Query(GuardedDeclarations entry, PresenceConditions conditions, string uri, int offset, CancellationToken cancellation, GuardedCallBudget budget)
        {
            var sites = entry.CallSites;
            if (sites == null || !sites.HasPossible(uri, offset, cancellation)) { return null; }
            var analyzer = new GuardedCallMembers(entry, conditions, budget, cancellation);
            var staged = new List<GuardedCallMemberResult>(); bool other = false;
            foreach (var site in sites.Discover(uri, offset, budget))
            {
                var member = analyzer.FindMember(site.Region, site.Mapped);
                if (!analyzer.Recognizes(member)) { other = true; continue; }
                budget.Fact(); staged.Add(analyzer.Analyze(site.Region, member!));
            }
            if (staged.Count == 0) { return null; }
            if (other) { return new GuardedQueryResult(GuardedQueryStatus.UnknownContext, Array.Empty<GuardedLookupCandidate>()); }
            var candidates = new List<GuardedLookupCandidate>();
            foreach (var result in staged)
            {
                budget.Tick(); if (!result.Publishable) { return new GuardedQueryResult(GuardedQueryStatus.UnknownContext, Array.Empty<GuardedLookupCandidate>()); }
                foreach (var fact in result.Facts)
                {
                    budget.Tick(); if (fact.Kind != CallFactKind.KnownField) { continue; }
                    budget.Candidate(); candidates.Add(new GuardedLookupCandidate(fact.Condition, fact.Field!.Symbol, fact.Field.Composition));
                }
            }
            return new GuardedQueryResult(candidates.Count == 0 ? GuardedQueryStatus.NoBinding : GuardedQueryStatus.Resolved, candidates.AsReadOnly());
        }
    }
}
