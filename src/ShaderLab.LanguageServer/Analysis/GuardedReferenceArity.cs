using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.LanguageServer.Analysis
{
    // References-only negative evidence on the actual preprocessed call tree.
    // Incomplete signatures (including defaults/variadics) remain competitors.
    internal static class GuardedReferenceArity
    {
        internal static int? Count(ComposedHlsl composition, TextSpan binding, CancellationToken cancellation)
        {
            var budget = new WorkBudget(10000, "Reference arity syntax work budget exceeded (limit=10000).", cancellation);
            void Tick() => budget.Tick();
            var pending = new Stack<HlslNode>(); pending.Push(composition.Semantics.Parse.Root);
            HlslNode? call = null;
            while (pending.Count != 0)
            {
                Tick(); var node = pending.Pop();
                if (!node.Span.Contains(binding.Start)) { continue; }
                if (node.Kind == HlslNodeKind.CallExpression && node.Elements.FirstOrDefault() is HlslNode callee &&
                    callee.Kind == HlslNodeKind.NameExpression && callee.Span.Equals(binding)) { call = node; break; }
                foreach (var child in node.Elements.OfType<HlslNode>()) { Tick(); pending.Push(child); }
            }
            if (call == null) { return null; }
            if (composition.Semantics.Parse.Diagnostics.Any(d => d.Span.Start >= call.Span.Start && d.Span.Start <= call.Span.End)) { return null; }
            pending.Clear(); pending.Push(call);
            while (pending.Count != 0)
            {
                Tick(); var node = pending.Pop();
                if (node.Kind == HlslNodeKind.Unknown) { return null; }
                foreach (var element in node.Elements)
                {
                    Tick();
                    if (element is HlslToken token && (token.IsMissing || token.Kind == HlslTokenKind.Bad || token.Kind == HlslTokenKind.Directive)) { return null; }
                    if (element is HlslNode child) { pending.Push(child); }
                }
            }
            var punctuation = call.Elements.OfType<HlslToken>().ToArray();
            int count = call.Elements.OfType<HlslNode>().Count() - 1;
            if (punctuation.FirstOrDefault()?.Text != "(" || punctuation.LastOrDefault()?.Text != ")" ||
                punctuation.Count(t => t.Text == ",") != System.Math.Max(0, count - 1)) { return null; }
            return count;
        }
        internal static IReadOnlyList<GuardedLookupCandidate>? Rank(GuardedDeclarations entry,
            ShaderLab.Preprocessing.PresenceConditions conditions, GuardedRegionAnalysis region,
            TextSpan binding, IReadOnlyList<GuardedLookupCandidate> candidates, CancellationToken token)
        {
            var budget = new GuardedCallBudget(token);
            var pending = new Stack<HlslNode>(); pending.Push(region.Composition.Semantics.Parse.Root);
            while (pending.Count != 0)
            {
                budget.Tick(); var node = pending.Pop();
                if (!node.Span.Contains(binding.Start)) { continue; }
                if (ConditionalArgumentInputs.CompleteCall(node, budget.Tick, out var name, out _) && name!.Span.Equals(binding))
                {
                    var relation = ConditionalArgumentInputs.EvaluateReferences(entry, conditions, region, node, budget, token);
                    if (relation.Coverage != ArgumentRelationCoverage.Complete) { return null; }
                    var selected = new List<GuardedLookupCandidate>();
                    foreach (var fact in relation.Facts)
                    {
                        budget.Tick(); if (fact.Kind != ArgumentApplicabilityKind.KnownApplicable) { continue; }
                        // Do not replace the lookup's canonical symbol/composition identity.
                        foreach (var candidate in candidates)
                        {
                            budget.Tick();
                            if (ReferenceEquals(candidate.Symbol, fact.Overload.Symbol) && ReferenceEquals(candidate.Composition, fact.Overload.Declaration?.Composition))
                            { selected.Add(new GuardedLookupCandidate(fact.Condition, candidate.Symbol, candidate.Composition)); }
                        }
                    }
                    return selected;
                }
                foreach (var child in node.Elements.OfType<HlslNode>()) { budget.Tick(); pending.Push(child); }
            }
            return null;
        }
        internal static bool Keep(GuardedLookupCandidate candidate, int count) =>
            candidate.Symbol.Kind != HlslSymbolKind.Function || candidate.Symbol.FunctionSignature?.IsComplete != true ||
            candidate.Symbol.FunctionSignature.Parameters.Count == count;
    }
}
