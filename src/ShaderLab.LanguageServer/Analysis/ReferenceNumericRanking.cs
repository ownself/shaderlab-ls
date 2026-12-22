using System;
using System.Collections.Generic;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Semantics;

namespace ShaderLab.LanguageServer.Analysis
{
    // References-only conversion ordering. The applicability relation's historical
    // NoMatch is intentionally not conversion evidence. Unknown competitors block proof.
    internal static class ReferenceNumericRanking
    {
        // Formal source-level policy: HLSL Overload.ICS.SCS/Comparing and Conv.rank.float.
        // This does not assert parity with every legacy FXC/Unity target representation.
        private enum ConversionRank
        {
            Exact, Extension, Promotion, PromotionExtension, Conversion, ConversionExtension,
            Truncation, PromotionTruncation, ConversionTruncation
        }
        internal static ArgumentApplicabilityResult Evaluate(GuardedDeclarations entry, PresenceConditions conditions,
            PresenceCondition domain, IReadOnlyList<ConditionalOverload> overloads,
            IReadOnlyList<IReadOnlyList<ConditionalArgumentType>> arguments, GuardedCallBudget budget, CancellationToken token)
        {
            int start = budget.Work;
            var syntax = new OwnedDeclaredTypeSyntax(entry, budget.Tick);
            PresenceCondition And(PresenceCondition a, PresenceCondition b) { budget.Tick(); return conditions.And(a, b); }
            PresenceCondition Or(PresenceCondition a, PresenceCondition b) { budget.Tick(); return conditions.Or(a, b); }
            PresenceCondition Not(PresenceCondition a) { budget.Tick(); return conditions.Not(a); }
            bool? Sat(PresenceCondition a) { budget.Tick(); return conditions.IsSatisfiable(a, token, 32); }
            string? Target(ConditionalOverload candidate, int index)
            {
                budget.Tick();
                var signature = candidate.Symbol.FunctionSignature;
                if (signature?.IsComplete != true || signature.Parameters.Count != arguments.Count || candidate.Declaration == null) { return null; }
                var parameter = signature.Parameters[index];
                foreach (var modifier in parameter.Modifiers) { budget.Tick(); if (modifier is "out" or "inout") { return null; } }
                var slot = syntax.Slot(candidate.Declaration, parameter.Type, index);
                return slot != null && syntax.PlainTypeName(slot)?.Text == parameter.Type.Name
                    ? ReferenceNumericIdentity.Classify(parameter.Type, budget.Tick) : null;
            }
            ConversionRank? Rank(string? target, HlslType? source)
            {
                var name = ReferenceNumericIdentity.Classify(source, budget.Tick);
                if (target == null || name == null) { return null; }
                if (target == name && source!.Kind != HlslTypeKind.Matrix) { return ConversionRank.Exact; }
                // Preserve the historical scalar int-to-float subset only.
                if (target == "float" && name == "int") { return ConversionRank.Conversion; }
                var targetFamily = ReferenceNumericIdentity.Family(target);
                var sourceFamily = ReferenceNumericIdentity.Family(name);
                if (targetFamily == null || sourceFamily == null) { return null; }
                int from = ReferenceNumericIdentity.Width(name), to = ReferenceNumericIdentity.Width(target);
                if (from > 1 && from < to) { return null; }
                bool promotion = sourceFamily == "half" && targetFamily == "float";
                bool conversion = sourceFamily == "float" && targetFamily == "half";
                if (from == to) { return promotion ? ConversionRank.Promotion : conversion ? ConversionRank.Conversion : ConversionRank.Exact; }
                if (from == 1) { return promotion ? ConversionRank.PromotionExtension : conversion ? ConversionRank.ConversionExtension : ConversionRank.Extension; }
                return promotion ? ConversionRank.PromotionTruncation : conversion ? ConversionRank.ConversionTruncation : ConversionRank.Truncation;
            }
            bool Widening(string? target, HlslType? source)
            {
                var name = ReferenceNumericIdentity.Classify(source, budget.Tick);
                return target != null && name != null && ReferenceNumericIdentity.Family(target) != null
                    && ReferenceNumericIdentity.Family(name) != null && ReferenceNumericIdentity.Width(name) > 1
                    && ReferenceNumericIdentity.Width(name) < ReferenceNumericIdentity.Width(target);
            }
            var active = new PresenceCondition[overloads.Count];
            var impossible = new PresenceCondition[overloads.Count];
            var viable = new PresenceCondition[overloads.Count];
            var targets = new string?[overloads.Count][];
            for (int i = 0; i < overloads.Count; i++)
            {
                budget.Tick(); budget.Candidate(); active[i] = And(domain, overloads[i].Condition);
                viable[i] = active[i]; impossible[i] = conditions.False; targets[i] = new string?[arguments.Count];
                var signature = overloads[i].Symbol.FunctionSignature;
                if (signature?.IsComplete == true && signature.Parameters.Count != arguments.Count) { viable[i] = conditions.False; continue; }
                if (signature?.IsComplete != true || arguments.Count == 0) { viable[i] = conditions.False; continue; }
                for (int p = 0; p < arguments.Count; p++)
                {
                    targets[i][p] = Target(overloads[i], p);
                    var covered = conditions.False; var bad = conditions.False;
                    var widening = conditions.False; var notWidening = conditions.False;
                    foreach (var value in arguments[p])
                    {
                        budget.Tick(); var region = And(active[i], value.Condition);
                        covered = Or(covered, region);
                        if (!Rank(targets[i][p], value.Type).HasValue) { bad = Or(bad, region); }
                        if (Widening(targets[i][p], value.Type)) { widening = Or(widening, region); }
                        else { notWidening = Or(notWidening, region); }
                    }
                    viable[i] = And(viable[i], And(covered, Not(bad)));
                    impossible[i] = Or(impossible[i], And(covered, And(widening, Not(notWidening))));
                }
                foreach (var target in targets[i]) { budget.Tick(); if (target == null) { impossible[i] = conditions.False; } }
            }
            var winners = new PresenceCondition[overloads.Count]; var resolved = conditions.False;
            for (int i = 0; i < overloads.Count; i++)
            {
                var winner = viable[i];
                for (int j = 0; j < overloads.Count; j++)
                {
                    budget.Tick(); if (i == j) { continue; }
                    var signature = overloads[j].Symbol.FunctionSignature;
                    if (signature?.IsComplete == true && signature.Parameters.Count != arguments.Count) { continue; }
                    var nonworse = And(viable[i], viable[j]); var strict = conditions.False;
                    for (int p = 0; p < arguments.Count; p++)
                    {
                        var good = conditions.False; var bad = conditions.False; var better = conditions.False;
                        foreach (var value in arguments[p])
                        {
                            budget.Tick(); budget.Fact(); var region = And(nonworse, value.Condition);
                            ConversionRank? a = Rank(targets[i][p], value.Type), b = Rank(targets[j][p], value.Type);
                            // Equal formal ranks are indistinguishable; another argument must be strict.
                            if (a.HasValue && b.HasValue && a <= b)
                            { good = Or(good, region); if (a < b) { better = Or(better, region); } }
                            else { bad = Or(bad, region); }
                        }
                        nonworse = And(nonworse, And(good, Not(bad))); strict = Or(strict, better);
                    }
                    winner = And(winner, Or(Or(Not(active[j]), impossible[j]), And(nonworse, strict)));
                }
                winners[i] = winner; resolved = Or(resolved, winner);
            }
            var facts = new List<ArgumentApplicabilityFact>();
            for (int i = 0; i < overloads.Count; i++)
            {
                Add(winners[i], ArgumentApplicabilityKind.KnownApplicable);
                Add(And(active[i], And(resolved, Not(winners[i]))), ArgumentApplicabilityKind.NoMatch);
                Add(And(active[i], Not(resolved)), ArgumentApplicabilityKind.Unknown);
                void Add(PresenceCondition region, ArgumentApplicabilityKind kind)
                { if (Sat(region) == false) { return; } budget.Fact(); facts.Add(new ArgumentApplicabilityFact(overloads[i], region, kind)); }
            }
            return new ArgumentApplicabilityResult(ArgumentRelationExecution.Accepted,
                Sat(And(domain, Not(resolved))) == false ? ArgumentRelationCoverage.Complete : ArgumentRelationCoverage.HasUnknown,
                facts.AsReadOnly(), budget.Work - start, 0);
        }
    }
}
