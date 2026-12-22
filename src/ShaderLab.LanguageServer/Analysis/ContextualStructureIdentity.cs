using System;
using System.Collections.Generic;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.LanguageServer.Analysis
{
    // Query-local evidence only. A canonical shell is selected explicitly, never by symbol ID.
    internal sealed class ContextualStructureIdentity
    {
        internal sealed class Evidence
        {
            internal Evidence(PresenceCondition condition, CallDeclarationRef identity)
            { Condition = condition; Identity = identity; }
            internal PresenceCondition Condition { get; }
            internal CallDeclarationRef Identity { get; }
        }
        private readonly GuardedDeclarations entry;
        private readonly PresenceConditions conditions;
        private readonly Action tick, fact;
        private readonly Action? satisfiabilityWork;
        private readonly CancellationToken cancellation;
        private readonly OwnedDeclaredTypeSyntax syntax;
        internal ContextualStructureIdentity(GuardedDeclarations entry, PresenceConditions conditions, Action tick, Action fact, CancellationToken cancellation, Action? satisfiabilityWork = null)
        { this.entry = entry; this.conditions = conditions; this.tick = tick; this.fact = fact; this.cancellation = cancellation; this.satisfiabilityWork = satisfiabilityWork; syntax = new OwnedDeclaredTypeSyntax(entry, tick); }
        private PresenceCondition And(PresenceCondition a, PresenceCondition b) { tick(); return conditions.And(a, b); }
        private PresenceCondition Not(PresenceCondition a) { tick(); return conditions.Not(a); }
        private bool? Sat(PresenceCondition a) { tick(); return conditions.IsSatisfiable(a, cancellation, 32, satisfiabilityWork); }
        internal IReadOnlyList<Evidence> Resolve(CallDeclarationRef? declaration, HlslType? type, int? ordinal, PresenceCondition active)
        {
            var result = new List<Evidence>();
            tick();
            if (entry.Status != GuardedAnalysisStatus.Accepted || declaration == null || type == null || (type.Kind != HlslTypeKind.Unknown && type.Kind != HlslTypeKind.Structure)) { return result; }
            var slot = syntax.Slot(declaration, type, ordinal);
            if (slot == null) { return result; }
            var typeName = syntax.PlainTypeName(slot);
            if (typeName == null) { return result; }
            HlslBinding? binding = null;
            foreach (var candidate in declaration.Composition.Semantics.Bindings)
            {
                tick(); if (!candidate.Span.Equals(typeName.Span)) { continue; }
                if (binding != null) { return result; }
                binding = candidate;
            }
            if (binding == null) { return result; }
            active = And(active, declaration.Region.Condition);
            if (binding.Candidates.Count == 1)
            {
                tick(); var symbol = binding.Candidates[0];
                var identity = new CallDeclarationRef(declaration.Region, symbol);
                if (symbol.Kind != HlslSymbolKind.Structure || !syntax.OwnSymbol(identity)) { return result; }
                // The exact owned shell symbol is already the canonical identity. Member-composition
                // symbols do not normalize merely because a shell has the same spelling.
                if (Sat(active) != false) { fact(); result.Add(new Evidence(active, identity)); }
                return result;
            }
            if (binding.Candidates.Count != 0 || binding.Reason != "Unresolved type") { return result; }
            // Every competitor is considered before a unique conditional portion is certified.
            var candidates = new List<Evidence>();
            foreach (var container in entry.Declarations)
            {
                tick();
                if (container.Container < 0 || container.Symbol.Kind != HlslSymbolKind.Structure || container.Symbol.Name != binding.Name) { continue; }
                foreach (var region in entry.Regions)
                {
                    tick();
                    if (!ReferenceEquals(region.Composition, container.Composition) || region.Ordinal >= declaration.Region.Ordinal) { continue; }
                    var identity = new CallDeclarationRef(region, container.Symbol);
                    if (!syntax.OwnSymbol(identity)) { continue; }
                    var condition = And(active, And(region.Condition, container.Condition));
                    if (Sat(condition) == false) { continue; }
                    fact(); candidates.Add(new Evidence(condition, identity));
                }
            }
            for (int i = 0; i < candidates.Count; i++)
            {
                tick(); var unique = candidates[i].Condition;
                for (int j = 0; j < candidates.Count; j++)
                { tick(); if (i != j) { unique = And(unique, Not(candidates[j].Condition)); } }
                if (Sat(unique) == false) { continue; }
                fact(); result.Add(new Evidence(unique, candidates[i].Identity));
            }
            return result;
        }
        internal bool Same(Evidence left, Evidence right)
        {
            tick(); return ReferenceEquals(left.Identity.Region, right.Identity.Region)
                && ReferenceEquals(left.Identity.Composition, right.Identity.Composition)
                && ReferenceEquals(left.Identity.Symbol, right.Identity.Symbol);
        }
    }
}
