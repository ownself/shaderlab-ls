using System;
using System.Collections.Generic;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.LanguageServer.Analysis
{
    // Separate from editor lookup: NoBinding there also means absent names or prefixes.
    internal static class MissingFieldDiagnostics
    {
        internal static IReadOnlyList<TextSpan> Find(DocumentAnalysis document, CancellationToken cancellation, int maximumWork = 100000, Action<TextSpan, int>? staged = null, Action? sharedTick = null, bool propagateBudget = false)
        {
            var empty = Array.Empty<TextSpan>();
            cancellation.ThrowIfCancellationRequested();
            if (document.Parse == null || document.Parse.Diagnostics.Count != 0 || document.EntryPlans.Count == 0) { return empty; }
            var budget = new WorkBudget(maximumWork, "Missing field diagnostic work budget exceeded.", cancellation, parentTick: sharedTick);
            void Tick() => budget.Tick();
            try
            {
                return AuthoritativeConsumerProofs.Reduce(document, FindInEntry, Tick);
            }
            catch (GuardedQueryBudgetException) when (!propagateBudget) { return empty; }
            catch (GuardedAnalysisException error) when (!propagateBudget && error.Status == GuardedAnalysisStatus.BudgetExceeded) { return empty; }

            HashSet<TextSpan> FindInEntry(RoutedHlslEntry route)
            {
                var entry = route.Analysis; var conditions = route.Conditions;
                var noProof = new HashSet<TextSpan>();
                if (entry.Status != GuardedAnalysisStatus.Accepted || entry.Limitations.Count != 0) { return noProof; }
                PresenceCondition And(PresenceCondition a, PresenceCondition b) { Tick(); return conditions.And(a, b); }
                PresenceCondition Or(PresenceCondition a, PresenceCondition b) { Tick(); return conditions.Or(a, b); }
                bool Covered(PresenceCondition domain, PresenceCondition coverage)
                { Tick(); return conditions.IsSatisfiable(And(domain, conditions.Not(coverage)), cancellation, 32, Tick) == false; }
                bool Possible(PresenceCondition condition)
                { Tick(); return conditions.IsSatisfiable(condition, cancellation, 32, Tick) != false; }
                if (!LiteralEntry(document, entry, Tick)) { return noProof; }
                var states = new Dictionary<TextSpan, bool>();
                var resolver = new ContextualStructureIdentity(entry, conditions, Tick, Tick, cancellation, Tick);
                foreach (var region in entry.Regions)
                {
                    Tick(); var composition = region.Composition;
                    var pending = new Stack<HlslNode>(); pending.Push(composition.Semantics.Parse.Root);
                    while (pending.Count != 0)
                    {
                        Tick(); var node = pending.Pop();
                        foreach (var element in node.Elements) { Tick(); if (element is HlslNode child) { pending.Push(child); } }
                        if (node.Kind != HlslNodeKind.MemberExpression || node.Elements.Count != 3
                            || !(node.Elements[2] is HlslToken field) || field.IsMissing || field.Kind != HlslTokenKind.Identifier) { continue; }
                        TextSpan? original = null;
                        foreach (var mapped in composition.Map) { Tick(); if (mapped.Span.Equals(field.Span)) { original = mapped.Origin.Span; } }
                        if (!original.HasValue) { return noProof; }
                        bool absent = false;
                        if (node.Elements[0] is HlslNode receiver && receiver.Kind == HlslNodeKind.NameExpression
                            && receiver.Elements.Count == 1 && receiver.Elements[0] is HlslToken name && !name.IsMissing
                            && node.Elements[1] is HlslToken dot && dot.Text == "." && !dot.IsMissing)
                        {
                            HlslBinding? binding = null;
                            foreach (var use in composition.Semantics.Bindings) { Tick(); if (use.Span.Equals(name.Span)) { binding = use; } }
                            // No root-name reconstruction: only an actual owned local binding.
                            if (binding != null && binding.Candidates.Count == 1)
                            {
                                var symbol = binding.Candidates[0];
                                if ((symbol.Kind == HlslSymbolKind.Variable || symbol.Kind == HlslSymbolKind.Parameter)
                                    && !ReferenceEquals(symbol.Scope, composition.Semantics.RootScope))
                                {
                                    var covered = conditions.False; bool match = false;
                                    foreach (var identity in resolver.Resolve(new CallDeclarationRef(region, symbol), symbol.Type, null, region.Condition))
                                    {
                                        Tick();
                                        foreach (var container in entry.Declarations)
                                        {
                                            Tick();
                                            if (container.Container < 0 || !ReferenceEquals(container.Symbol, identity.Identity.Symbol)
                                                || !ReferenceEquals(container.Composition, identity.Identity.Composition)) { continue; }
                                            var active = And(identity.Condition, container.Condition);
                                            covered = Or(covered, active);
                                            foreach (var member in entry.Members)
                                            {
                                                Tick();
                                                if (member.Container == container.Container && member.Symbol.Name == field.Text
                                                    && Possible(And(active, member.Condition))) { match = true; }
                                            }
                                        }
                                    }
                                    absent = !match && Possible(region.Condition) && Covered(region.Condition, covered);
                                }
                            }
                        }
                        // Every mapped occurrence must independently prove absence. Unknown is a veto.
                        states[original.Value] = absent && (!states.TryGetValue(original.Value, out bool previous) || previous);
                        if (states[original.Value]) { staged?.Invoke(original.Value, budget.Count); }
                    }
                }
                var result = new HashSet<TextSpan>();
                foreach (var state in states) { Tick(); if (state.Value) { result.Add(state.Key); } }
                return result;
            }
        }
        internal static bool LiteralEntry(DocumentAnalysis document, GuardedDeclarations entry, Action Tick)
        {
                // An entry-wide provenance veto deliberately excludes includes and macro expansions,
                // including a macro used only in a receiver's declaration/type slot.
                var compositions = new Dictionary<ComposedHlsl, bool>();
                foreach (var region in entry.Regions) { Tick(); compositions[region.Composition] = false; }
                foreach (var declaration in entry.Declarations)
                { Tick(); if (declaration.Container >= 0) { compositions[declaration.Composition] = true; } }
                foreach (var member in entry.Members) { Tick(); compositions[member.Composition] = true; }
                foreach (var item in compositions)
                {
                    Tick(); var composition = item.Key;
                    if (composition.Semantics.Parse.Diagnostics.Count != 0) { return false; }
                    for (int index = 0; index < composition.Map.Count; index++)
                    {
                        Tick(); var mapped = composition.Map[index]; var origin = mapped.Origin;
                        // Both canonical shells and member compositions append exactly one
                        // parser-only semicolon using the preceding closing brace's source span.
                        if (item.Value && index == composition.Map.Count - 1 && index > 0 && origin.Text == ";")
                        {
                            var closing = composition.Map[index - 1].Origin;
                            if (closing.Text == "}" && origin.Uri == closing.Uri && origin.Span.Equals(closing.Span)
                                && origin.Origins.Count == 0 && origin.SourceParts.Count == 1
                                && origin.SourceParts[0].Equals(origin.Span)) { continue; }
                        }
                        if (origin.Uri != document.Document.Uri || origin.Origins.Count != 0 || origin.SourceParts.Count != 1
                            || !origin.SourceParts[0].Equals(origin.Span) || origin.Span.Length != origin.Text.Length
                            || origin.Span.End > document.Source.Length
                            || document.Source.Text.Substring(origin.Span.Start, origin.Span.Length) != origin.Text) { return false; }
                    }
                }
            return true;
        }
    }
}
