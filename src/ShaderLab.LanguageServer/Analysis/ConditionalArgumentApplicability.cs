using System;
using System.Collections.Generic;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Semantics;

namespace ShaderLab.LanguageServer.Analysis
{
    internal enum ArgumentApplicabilityKind { KnownApplicable, NoMatch, Unknown }
    internal enum ArgumentRelationExecution { Accepted, BudgetExceeded }
    internal enum ArgumentRelationCoverage { Complete, HasUnknown, Unproven }

    // Entry-local argument facts; no general expression inference or overload ranking.
    internal sealed class ConditionalArgumentType
    {
        internal ConditionalArgumentType(PresenceCondition condition, HlslType? type, CallDeclarationRef? declaration = null, bool isReadOnlyExpression = false, BuiltinRuleIdentity? builtinRule = null)
        { Condition = condition; Type = type; Declaration = declaration; IsReadOnlyExpression = isReadOnlyExpression; BuiltinRule = builtinRule; }
        internal BuiltinRuleIdentity? BuiltinRule { get; }
        internal bool IsReadOnlyExpression { get; }
        internal PresenceCondition Condition { get; }
        internal HlslType? Type { get; }
        // Parsed inputs retain the declaration's analysis, guarded context and symbol identity.
        internal CallDeclarationRef? Declaration { get; }
    }
    internal sealed class ConditionalOverload
    {
        internal ConditionalOverload(HlslSemanticResult owner, HlslSymbol symbol, PresenceCondition condition, CallDeclarationRef? declaration = null, Action? tick = null)
        {
            bool found = false;
            foreach (var candidate in owner.Symbols) { tick?.Invoke(); if (ReferenceEquals(candidate, symbol)) { found = true; break; } }
            if (!found || symbol.Kind != HlslSymbolKind.Function) { throw new ArgumentException("Expected a function owned by this analysis.", nameof(symbol)); }
            Owner = owner; Symbol = symbol; Condition = condition; Declaration = declaration;
        }
        // Numeric symbol IDs and equal signatures never merge declarations from distinct analyses.
        internal CallDeclarationRef? Declaration { get; }
        internal HlslSemanticResult Owner { get; }
        internal HlslSymbol Symbol { get; }
        internal PresenceCondition Condition { get; }
    }
    internal sealed class ArgumentApplicabilityFact
    {
        internal ArgumentApplicabilityFact(ConditionalOverload overload, PresenceCondition condition, ArgumentApplicabilityKind kind)
        { Overload = overload; Condition = condition; Kind = kind; }
        internal ConditionalOverload Overload { get; }
        internal PresenceCondition Condition { get; }
        internal ArgumentApplicabilityKind Kind { get; }
    }
    internal sealed class ArgumentApplicabilityResult
    {
        internal ArgumentApplicabilityResult(ArgumentRelationExecution execution, ArgumentRelationCoverage coverage, IReadOnlyList<ArgumentApplicabilityFact> facts, int work, int associations)
        { Execution = execution; Coverage = coverage; Facts = facts; Work = work; Associations = associations; }
        internal ArgumentRelationExecution Execution { get; }
        internal ArgumentRelationCoverage Coverage { get; }
        internal IReadOnlyList<ArgumentApplicabilityFact> Facts { get; }
        internal int Work { get; }
        internal int Associations { get; }
    }

    // Caller supplies entry-local guarded facts. No parser,
    // binding guesses, overload ranking, nested evaluation or function-body traversal.
    // Matching uses only the shared finite SupportedArgumentRules.
    internal sealed class ConditionalArgumentApplicability
    {
        private readonly PresenceConditions conditions;
        private readonly CancellationToken cancellation;
        private readonly int workLimit;
        private int work, associations;
        private readonly int startWork;
        private readonly GuardedCallBudget? budget;
        private readonly ContextualStructureIdentity? structures;
        private readonly ContextualArrayIdentity? arrays;
        private readonly ContextualResourceIdentity? resources;
        private sealed class WorkExceeded : Exception { }
        private ConditionalArgumentApplicability(PresenceConditions conditions, int workLimit, CancellationToken cancellation, GuardedCallBudget budget, GuardedDeclarations? entry = null)
        {
            this.conditions = conditions; this.workLimit = workLimit; this.cancellation = cancellation; this.budget = budget; startWork = budget.Work;
            if (entry != null) { resources = new ContextualResourceIdentity(entry.Regions, Tick, budget.Fact); arrays = new ContextualArrayIdentity(entry.Regions, Tick, budget.Fact); structures = new ContextualStructureIdentity(entry, conditions, Tick, budget.Fact, cancellation); }
        }
        private void Tick()
        {
            cancellation.ThrowIfCancellationRequested();
            if (work >= workLimit) { throw new WorkExceeded(); }
            budget?.Tick(); work++;
        }
        private PresenceCondition And(PresenceCondition a, PresenceCondition b) { Tick(); return conditions.And(a, b); }
        private PresenceCondition Or(PresenceCondition a, PresenceCondition b) { Tick(); return conditions.Or(a, b); }
        private PresenceCondition Not(PresenceCondition a) { Tick(); return conditions.Not(a); }
        private bool? Sat(PresenceCondition a) { Tick(); return conditions.IsSatisfiable(a, cancellation, 32); }
        private void Own(PresenceCondition a) { Tick(); conditions.And(conditions.True, a); }

        internal static ArgumentApplicabilityResult Evaluate(PresenceConditions conditions, PresenceCondition domain,
            IReadOnlyList<ConditionalOverload> overloads, IReadOnlyList<IReadOnlyList<ConditionalArgumentType>> arguments,
            int workLimit = 100000, CancellationToken cancellation = default, GuardedDeclarations? entry = null)
        {
            if (workLimit < 0) { throw new ArgumentOutOfRangeException(nameof(workLimit)); }
            var relation = new ConditionalArgumentApplicability(conditions, workLimit, cancellation, new GuardedCallBudget(cancellation, workLimit, preflightWorkLimit: true), entry);
            try { return relation.Run(domain, overloads, arguments); }
            catch (WorkExceeded) { return relation.Failure(); }
            catch (GuardedQueryBudgetException) { return relation.Failure(); }
            catch (GuardedAnalysisException e) when (e.Status == GuardedAnalysisStatus.BudgetExceeded) { return relation.Failure(); }
        }
        internal static ArgumentApplicabilityResult EvaluateShared(PresenceConditions conditions, PresenceCondition domain,
            IReadOnlyList<ConditionalOverload> overloads, IReadOnlyList<IReadOnlyList<ConditionalArgumentType>> arguments,
            GuardedCallBudget budget, CancellationToken cancellation, GuardedDeclarations? entry = null)
            => new ConditionalArgumentApplicability(conditions, int.MaxValue, cancellation, budget, entry).Run(domain, overloads, arguments);
        private ArgumentApplicabilityResult Failure() => new ArgumentApplicabilityResult(ArgumentRelationExecution.BudgetExceeded,
            ArgumentRelationCoverage.Unproven, Array.Empty<ArgumentApplicabilityFact>(), budget!.Work - startWork, associations);
        private ArgumentApplicabilityResult Run(PresenceCondition domain, IReadOnlyList<ConditionalOverload> overloads,
            IReadOnlyList<IReadOnlyList<ConditionalArgumentType>> arguments)
        {
            // Validate every input, including inactive facts, through the arena's ownership check.
            Own(domain);
            foreach (var overload in overloads) { Own(overload.Condition); }
            foreach (var argument in arguments) { foreach (var fact in argument) { Own(fact.Condition); } }
            var facts = new List<ArgumentApplicabilityFact>(); var unknownCoverage = conditions.False;
            foreach (var overload in overloads)
            {
                Tick(); var active = And(domain, overload.Condition);
                if (Sat(active) == false) { continue; }
                var signature = overload.Symbol.FunctionSignature;
                var known = active; var possible = active;
                if (signature == null || !signature.IsComplete) { known = conditions.False; }
                else if (signature.Parameters.Count != arguments.Count) { known = possible = conditions.False; }
                else
                {
                    for (int i = 0; i < arguments.Count; i++)
                    {
                        Tick(); var covered = conditions.False; var matching = conditions.False;
                        var uncertain = conditions.False; var mismatching = conditions.False;
                        foreach (var alternative in arguments[i])
                        {
                            Tick(); budget?.Fact(); associations++;
                            var region = And(possible, alternative.Condition);
                            if (Sat(region) == false) { continue; }
                            covered = Or(covered, region);
                            var match = SupportedArgumentRules.Match(signature.Parameters[i], alternative.Type, Tick, alternative.IsReadOnlyExpression);
                            if (match == ArgumentApplicabilityKind.Unknown && arrays != null && overload.Declaration != null
                                && ReferenceEquals(overload.Declaration.Symbol, overload.Symbol)
                                && ReferenceEquals(overload.Declaration.Composition.Semantics, overload.Owner))
                            { match = arrays.Match(overload.Declaration, signature.Parameters[i], alternative); }
                            if (match == ArgumentApplicabilityKind.Unknown && resources != null && overload.Declaration != null
                                && ReferenceEquals(overload.Declaration.Symbol, overload.Symbol)
                                && ReferenceEquals(overload.Declaration.Composition.Semantics, overload.Owner))
                            { match = resources.Match(overload.Declaration, signature.Parameters[i], alternative); }
                            if (match == ArgumentApplicabilityKind.Unknown && structures != null && !alternative.IsReadOnlyExpression)
                            {
                                bool input = true;
                                foreach (var modifier in signature.Parameters[i].Modifiers)
                                { Tick(); if (modifier == "out" || modifier == "inout") { input = false; } }
                                if (input && overload.Declaration != null
                                    && ReferenceEquals(overload.Declaration.Symbol, overload.Symbol)
                                    && ReferenceEquals(overload.Declaration.Composition.Semantics, overload.Owner))
                                {
                                    var targets = structures.Resolve(overload.Declaration, signature.Parameters[i].Type, i, region);
                                    var sources = structures.Resolve(alternative.Declaration, alternative.Type, null, region);
                                    var proven = conditions.False;
                                    foreach (var target in targets)
                                    {
                                        foreach (var source in sources)
                                        {
                                            Tick(); var overlap = And(target.Condition, source.Condition);
                                            if (Sat(overlap) == false) { continue; }
                                            budget!.Fact(); associations++;
                                            proven = Or(proven, overlap);
                                            if (structures.Same(target, source)) { matching = Or(matching, overlap); }
                                            else { mismatching = Or(mismatching, overlap); }
                                        }
                                    }
                                    uncertain = Or(uncertain, And(region, Not(proven)));
                                    continue;
                                }
                            }
                            if (match == ArgumentApplicabilityKind.Unknown) { uncertain = Or(uncertain, region); }
                            else if (match == ArgumentApplicabilityKind.KnownApplicable) { matching = Or(matching, region); }
                            else { mismatching = Or(mismatching, region); }
                        }
                        // Missing type coverage is unknown, not a proof of inapplicability.
                        uncertain = Or(uncertain, And(possible, Not(covered)));
                        known = And(known, And(matching, Not(Or(uncertain, mismatching))));
                        possible = And(possible, Or(matching, uncertain));
                    }
                }
                var unknown = And(possible, Not(known));
                unknownCoverage = Or(unknownCoverage, unknown);
                Add(overload, known, ArgumentApplicabilityKind.KnownApplicable);
                Add(overload, And(active, Not(possible)), ArgumentApplicabilityKind.NoMatch);
                Add(overload, unknown, ArgumentApplicabilityKind.Unknown);
            }
            var unresolved = Sat(And(domain, unknownCoverage));
            return new ArgumentApplicabilityResult(ArgumentRelationExecution.Accepted,
                unresolved == false ? ArgumentRelationCoverage.Complete : unresolved == true ? ArgumentRelationCoverage.HasUnknown : ArgumentRelationCoverage.Unproven,
                facts.AsReadOnly(), budget!.Work - startWork, associations);

            void Add(ConditionalOverload overload, PresenceCondition condition, ArgumentApplicabilityKind kind)
            {
                if (Sat(condition) == false) { return; }
                Tick(); budget?.Fact(); facts.Add(new ArgumentApplicabilityFact(overload, condition, kind));
            }
        }
    }
}
