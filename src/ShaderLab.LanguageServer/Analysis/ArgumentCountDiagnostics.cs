using System;
using System.Collections.Generic;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.LanguageServer.Analysis
{
    // Absence certificate over callable signatures, not applicability or lookup NoBinding.
    internal static class ArgumentCountDiagnostics
    {
        internal static IReadOnlyList<TextSpan> Find(DocumentAnalysis document, CancellationToken cancellation,
            GuardedCallBudget budget, Action<TextSpan, int>? staged = null)
        {
            var empty = Array.Empty<TextSpan>();
            budget.Tick();
            if (document.Parse == null || document.Parse.Diagnostics.Count != 0 || document.EntryPlans.Count == 0) { return empty; }
            return AuthoritativeConsumerProofs.Reduce(document, FindInEntry, budget.Tick);

            HashSet<TextSpan> FindInEntry(RoutedHlslEntry route)
            {
                var noProof = new HashSet<TextSpan>();
                if (route.Analysis.Status != GuardedAnalysisStatus.Accepted || route.Analysis.Limitations.Count != 0
                    || !MissingFieldDiagnostics.LiteralEntry(document, route.Analysis, budget.Tick)) { return noProof; }
                var entry = route.Analysis; var conditions = route.Conditions;
                PresenceCondition And(PresenceCondition a, PresenceCondition b) { budget.Tick(); return conditions.And(a, b); }
                bool? Sat(PresenceCondition condition) { budget.Tick(); return conditions.IsSatisfiable(condition, cancellation, 32, budget.Tick); }
                var states = new Dictionary<TextSpan, bool>();
                foreach (var use in entry.Regions)
                {
                    budget.Tick(); var pending = new Stack<HlslNode>(); pending.Push(use.Composition.Semantics.Parse.Root);
                    while (pending.Count != 0)
                    {
                        budget.Tick(); var node = pending.Pop();
                        foreach (var element in node.Elements) { budget.Tick(); if (element is HlslNode child) { pending.Push(child); } }
                        if (!ConditionalArgumentInputs.CompleteCall(node, budget.Tick, out var name, out var arguments)) { continue; }
                        TextSpan? original = null;
                        foreach (var mapped in use.Composition.Map) { budget.Tick(); if (mapped.Span.Equals(name!.Span)) { original = mapped.Origin.Span; } }
                        if (!original.HasValue) { return noProof; }
                        var covered = conditions.False; bool valid = true;
                        foreach (var declaration in ConditionalArgumentInputs.Names(entry.Regions, use, name!, budget.Tick, budget.Fact))
                        {
                            budget.Candidate(); var active = And(use.Condition, declaration.Region.Condition);
                            if (Sat(active) == false) { continue; }
                            var signature = declaration.Symbol.FunctionSignature;
                            if (declaration.Symbol.Kind != HlslSymbolKind.Function || signature == null || !signature.IsComplete
                                || signature.ReturnType.Kind == HlslTypeKind.Unknown)
                            { valid = false; continue; }
                            foreach (var parameter in signature.Parameters)
                            {
                                budget.Tick(); var type = parameter.Type;
                                while (type.Kind == HlslTypeKind.Array && type.ElementType != null) { budget.Tick(); type = type.ElementType; }
                                if (type.Kind == HlslTypeKind.Unknown) { valid = false; }
                            }
                            // Even unknown argument applicability at this arity is a veto.
                            if (signature.Parameters.Count == arguments.Count) { valid = false; }
                            budget.Tick(); covered = conditions.Or(covered, active);
                        }
                        budget.Tick(); var residual = And(use.Condition, conditions.Not(covered));
                        bool absent = valid && Sat(use.Condition) != false && Sat(residual) == false;
                        budget.Fact(); states[original.Value] = absent && (!states.TryGetValue(original.Value, out bool previous) || previous);
                        if (states[original.Value]) { staged?.Invoke(original.Value, budget.Work); }
                    }
                }
                var result = new HashSet<TextSpan>();
                foreach (var state in states) { budget.Tick(); if (state.Value) { result.Add(state.Key); } }
                return result;
            }
        }
    }
    internal sealed class ConservativeSemanticDiagnostics
    {
        internal IReadOnlyList<TextSpan> MissingFields { get; private set; } = Array.Empty<TextSpan>();
        internal IReadOnlyList<TextSpan> ArgumentCounts { get; private set; } = Array.Empty<TextSpan>();
        internal static ConservativeSemanticDiagnostics Find(DocumentAnalysis document, CancellationToken cancellation, int maximumWork = 100000,
            Action<TextSpan, int>? stagedArguments = null)
        {
            var result = new ConservativeSemanticDiagnostics(); var budget = new GuardedCallBudget(cancellation, maximumWork);
            try
            {
                var fields = MissingFieldDiagnostics.Find(document, cancellation, sharedTick: budget.Tick, propagateBudget: true);
                var arguments = ArgumentCountDiagnostics.Find(document, cancellation, budget, stagedArguments);
                result.MissingFields = fields; result.ArgumentCounts = arguments;
            }
            catch (GuardedQueryBudgetException) { }
            catch (GuardedAnalysisException error) when (error.Status == GuardedAnalysisStatus.BudgetExceeded) { }
            return result;
        }
    }
}
