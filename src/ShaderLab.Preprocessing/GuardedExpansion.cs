using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace ShaderLab.Preprocessing
{
    public sealed class GuardedExpansionAlternative
    {
        internal GuardedExpansionAlternative(PresenceCondition condition, IReadOnlyList<MacroToken> tokens, IReadOnlyCollection<string> undefined)
        { Condition = condition; Tokens = tokens; ExplicitlyUndefined = undefined; }
        public IReadOnlyCollection<string> ExplicitlyUndefined { get; }
        public PresenceCondition Condition { get; }
        public IReadOnlyList<MacroToken> Tokens { get; }
    }
    public sealed class GuardedExpansionResult
    {
        internal GuardedExpansionResult(List<GuardedExpansionAlternative> alternatives, List<string> limitations)
        { Alternatives = alternatives.AsReadOnly(); Limitations = limitations.AsReadOnly(); }
        public IReadOnlyList<GuardedExpansionAlternative> Alternatives { get; }
        public IReadOnlyList<string> Limitations { get; }
        public GuardedAnalysisStatus Status { get; internal set; }
        public IReadOnlyList<GuardedRejectionDetail> RejectionDetails { get; internal set; } = Array.Empty<GuardedRejectionDetail>();
    }
    /// <summary>Materializes only macro bindings relevant to one bounded lexical region.</summary>
    public static class GuardedExpansion
    {
        public static GuardedExpansionResult Expand(ConditionalOutputFragment fragment, ConditionalMacroBindings macros, PresenceConditions conditions, CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            conditions.And(fragment.Condition, conditions.True);
            if (!macros.Uses(conditions)) { throw new ArgumentException("Macro bindings belong to another analysis.", nameof(macros)); }
            var output = new List<GuardedExpansionAlternative>(); var limitations = new List<string>(); int work = 0; var status = GuardedAnalysisStatus.Accepted;
            var details = new List<GuardedRejectionDetail>();
            int identifierScans = 0;
            var unbound = new HashSet<string>(StringComparer.Ordinal);
            GuardedAnalysisException Budget(string quota, int consumed, int limit)
            {
                var first = fragment.Tokens.FirstOrDefault();
                var last = fragment.Tokens.LastOrDefault();
                var span = first?.Span;
                if (first != null && last != null && first.Uri == last.Uri && last.Span.End >= first.Span.Start)
                { span = new ShaderLab.Text.TextSpan(first.Span.Start, last.Span.End - first.Span.Start); }
                string reason = "Local conditional expansion budget exceeded: quota=" + quota + ", consumed=" + consumed + ", limit=" + limit + ", work=" + work + ", tokens=" + fragment.Tokens.Count;
                details.Add(new GuardedRejectionDetail("localExpansion", reason, first?.Uri, span));
                return new GuardedAnalysisException(GuardedAnalysisStatus.BudgetExceeded, reason);
            }
            // Independent finite scan budget: lexical identifiers are not conditional macro choices.
            void Scan()
            {
                cancellation.ThrowIfCancellationRequested();
                if (++identifierScans > 10000) { throw Budget("identifierScans", identifierScans, 10000); }
            }
            void Enqueue(Queue<string> pending, IReadOnlyList<MacroToken> tokens)
            {
                foreach (var token in tokens)
                {
                    Scan();
                    if (MacroEnvironment.Identifier(token.Text)) { pending.Enqueue(token.Text); }
                }
            }
            void Visit(PresenceCondition active, MacroEnvironment environment, HashSet<string> selected, Queue<string> pending, int pasteRound)
            {
                cancellation.ThrowIfCancellationRequested();
                if (conditions.IsSatisfiable(active, cancellation) == false) { return; }
                if (++work > 256) { throw Budget("work", work, 256); }
                if (selected.Count > 64) { throw Budget("selectedMacroBindings", selected.Count, 64); }
                while (pending.Count != 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    string name = pending.Dequeue();
                    Scan();
                    if (selected.Contains(name) || unbound.Contains(name)) { continue; }
                    var bindings = macros.AtVersion(name, fragment.MacroVersion, cancellation);
                    // Absence is stable for this fragment's fixed macro version, across branches.
                    if (bindings.Count == 0) { unbound.Add(name); continue; }
                    selected.Add(name);
                    if (selected.Count > 64) { throw Budget("selectedMacroBindings", selected.Count, 64); }
                    if (++work > 256) { throw Budget("work", work, 256); }
                    if (bindings.Count == 1 && ReferenceEquals(bindings[0].Condition, conditions.True))
                    {
                        var only = bindings[0];
                        if (only.Definition == null) { environment.Undefine(name); }
                        else
                        {
                            environment.Define(only.Definition);
                            Enqueue(pending, only.Definition.Replacement);
                        }
                        if (++work > 256) { throw Budget("work", work, 256); }
                        continue;
                    }
                    var covered = conditions.False;
                    foreach (var binding in bindings)
                    {
                        covered = conditions.Or(covered, binding.Condition);
                        var branch = conditions.And(active, binding.Condition);
                        if (conditions.IsSatisfiable(branch, cancellation) == false) { continue; }
                        var fork = environment.Fork(); var next = new Queue<string>(pending);
                        if (binding.Definition == null) { fork.Undefine(name); }
                        else
                        {
                            fork.Define(binding.Definition);
                            Enqueue(next, binding.Definition.Replacement);
                        }
                        Visit(branch, fork, new HashSet<string>(selected, StringComparer.Ordinal), next, pasteRound);
                    }
                    var unknown = conditions.And(active, conditions.Not(covered));
                    if (conditions.IsSatisfiable(unknown, cancellation) != false)
                    { Visit(unknown, environment.Fork(), new HashSet<string>(selected, StringComparer.Ordinal), new Queue<string>(pending), pasteRound); }
                    return;
                }
                if (selected.Count == 0 && fragment.Tokens.Count <= 10000)
                {
                    if (identifierScans + fragment.Tokens.Count > 10000) { throw Budget("identifierScans", identifierScans + fragment.Tokens.Count, 10000); }
                    identifierScans += fragment.Tokens.Count;
                    if (output.Count >= 32) { throw Budget("alternatives", output.Count + 1, 32); }
                    output.Add(new GuardedExpansionAlternative(active, fragment.Tokens, Array.Empty<string>()));
                    return;
                }
                var expanded = environment.Expand(fragment.Tokens, cancellation, 10000);
                if (expanded.Limitations.Count != 0) { throw new GuardedAnalysisException(GuardedAnalysisStatus.Unsupported, string.Join("; ", expanded.Limitations.Take(8))); }
                // Pasting can introduce a macro name not present in the lexical region or
                // replacement list. Re-expand up to a bounded number of paste rounds while
                // keeping conditional branching and budgets exact; never silently skip a known macro.
                Queue<string>? pastedMacros = null;
                foreach (var token in expanded.Tokens)
                {
                    Scan();
                    if (MacroEnvironment.Identifier(token.Text) && !selected.Contains(token.Text) && !unbound.Contains(token.Text))
                    {
                        var bindings = macros.AtVersion(token.Text, fragment.MacroVersion, cancellation);
                        if (bindings.Count == 0) { unbound.Add(token.Text); }
                        else
                        {
                            pastedMacros ??= new Queue<string>();
                            pastedMacros.Enqueue(token.Text);
                        }
                    }
                }
                if (pastedMacros != null)
                {
                    if (pasteRound >= 4)
                    { throw new GuardedAnalysisException(GuardedAnalysisStatus.Unsupported, "Conditional paste introduces a macro requiring further local expansion."); }
                    Visit(active, environment, selected, pastedMacros, pasteRound + 1);
                    return;
                }
                if (output.Count >= 32) { throw Budget("alternatives", output.Count + 1, 32); }
                output.Add(new GuardedExpansionAlternative(active, expanded.Tokens, selected.Where(environment.IsExplicitlyUndefined).ToList().AsReadOnly()));
            }
            try
            {
                var pending = new Queue<string>();
                Enqueue(pending, fragment.Tokens);
                Visit(fragment.Condition, new MacroEnvironment(), new HashSet<string>(StringComparer.Ordinal), pending, 0);
            }
            catch (GuardedAnalysisException error) { status = error.Status; limitations.Add(error.Message); }
            catch (InvalidOperationException error) { limitations.Add(error.Message); }
            if (limitations.Count != 0) { output.Clear(); }
            return new GuardedExpansionResult(output, limitations.Take(64).ToList()) { RejectionDetails = details.AsReadOnly(), Status = limitations.Count == 0 ? GuardedAnalysisStatus.Accepted : status == GuardedAnalysisStatus.Accepted ? GuardedAnalysisStatus.Unsupported : status };
        }
    }
}
