using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace ShaderLab.Preprocessing
{
    public sealed class GuardedScopeRecord
    {
        internal GuardedScopeRecord(int id, int parent, string kind, IReadOnlyList<MacroToken> header, string instance, PresenceCondition condition, int ordinal)
        { Id = id; Parent = parent; Kind = kind; Header = header; IncludeInstance = instance; Condition = condition; Ordinal = ordinal; }
        public PresenceCondition Condition { get; internal set; }
        public int Ordinal { get; }
        public string IncludeInstance { get; }
        public int Id { get; }
        public int Parent { get; }
        public string Kind { get; }
        public IReadOnlyList<MacroToken> Header { get; }
        public MacroToken? Closing { get; internal set; }
    }
    public sealed class GuardedStructuralDeclaration
    {
        internal GuardedStructuralDeclaration(int ordinal, int scope, PresenceCondition condition, IReadOnlyList<MacroToken> tokens, string instance)
        { Ordinal = ordinal; Scope = scope; Condition = condition; Tokens = tokens; IncludeInstance = instance; }
        public string IncludeInstance { get; }
        public int Ordinal { get; }
        public int Scope { get; }
        public PresenceCondition Condition { get; }
        public IReadOnlyList<MacroToken> Tokens { get; }
    }
    /// <summary>Expanded aggregate continuations. Completed declarations are not part of frontier identity.</summary>
    public sealed class GuardedStructure
    {
        private sealed class State
        {
            internal State(PresenceCondition condition) { Condition = condition; }
            internal PresenceCondition Condition;
            internal List<int> Scopes = new List<int>();
            internal List<MacroToken> Pending = new List<MacroToken>();
            internal int Braces;
            internal bool InitializerContinuation;
            internal int Parentheses;
            internal int Brackets;
            internal string Closure = "";
            internal string PendingInstance = "";
            internal State Fork(PresenceCondition condition)
            { return new State(condition) { Scopes = new List<int>(Scopes), Pending = new List<MacroToken>(Pending), Braces = Braces, InitializerContinuation = InitializerContinuation, Parentheses = Parentheses, Brackets = Brackets, Closure = Closure, PendingInstance = PendingInstance }; }
        }
        private GuardedStructure(List<GuardedScopeRecord> scopes, List<GuardedStructuralDeclaration> declarations, List<string> limitations)
        { Scopes = scopes.AsReadOnly(); Declarations = declarations.AsReadOnly(); Limitations = limitations.AsReadOnly(); }
        public IReadOnlyList<GuardedScopeRecord> Scopes { get; }
        public IReadOnlyList<GuardedStructuralDeclaration> Declarations { get; }
        public IReadOnlyList<string> Limitations { get; }
        public GuardedAnalysisStatus Status { get; internal set; }
        public IReadOnlyList<GuardedRejectionDetail> RejectionDetails { get; private set; } = Array.Empty<GuardedRejectionDetail>();
        public int WorkCount { get; private set; }
        public int PeakPendingTokens { get; private set; }
        public int StateCopies { get; private set; }
        public long AvoidedCopyWork { get; private set; }
        public static GuardedStructure Build(GuardedPreprocessingResult input, CancellationToken cancellation = default, PresenceCondition? definitionDomain = null)
        {
            var details = new List<GuardedRejectionDetail>();
            var scopes = new List<GuardedScopeRecord>(); var declarations = new List<GuardedStructuralDeclaration>();
            var arena = input.Conditions;
            bool projection = definitionDomain != null && input.HasDefinitionProjection && (input.Status == GuardedAnalysisStatus.DependencyFailure || input.Status == GuardedAnalysisStatus.ConditionalFailure);
            var limitations = projection ? new List<string>() : input.Limitations.Take(64).ToList();
            var frontier = new List<State> { new State(definitionDomain ?? arena.True) }; int work = 0, eventOrdinal = 0, peakPending = 0, copies = 0; long avoidedCopyWork = 0; var status = input.Status;
            void Tick(int amount = 1)
            {
                cancellation.ThrowIfCancellationRequested();
                if (amount > 1000000 - work) { throw new GuardedAnalysisException(GuardedAnalysisStatus.BudgetExceeded, "Guarded structural total work budget exceeded (work=" + work + ", requested=" + amount + ", limit=1000000, peakPending=" + peakPending + ", copies=" + copies + ")."); }
                work += amount;
            }
            State Fork(State state, PresenceCondition condition)
            {
                Tick(1 + state.Scopes.Count + state.Pending.Count);
                copies++;
                return state.Fork(condition);
            }
            bool HeaderMatches(GuardedScopeRecord scope, int parent, string instance, IReadOnlyList<MacroToken> header)
            {
                Tick();
                if (scope.Parent != parent || scope.IncludeInstance != instance || scope.Kind != header[0].Text || scope.Header.Count != header.Count) { return false; }
                for (int i = 0; i < header.Count; i++) { Tick(); if (!scope.Header[i].SameProvenance(header[i])) { return false; } }
                return true;
            }
            bool Equivalent(State first, State second)
            {
                Tick();
                if (first.InitializerContinuation != second.InitializerContinuation || first.Braces != second.Braces || first.Parentheses != second.Parentheses || first.Brackets != second.Brackets || first.Closure != second.Closure || first.PendingInstance != second.PendingInstance || first.Scopes.Count != second.Scopes.Count || first.Pending.Count != second.Pending.Count) { return false; }
                for (int i = 0; i < first.Scopes.Count; i++) { Tick(); if (first.Scopes[i] != second.Scopes[i]) { return false; } }
                for (int i = 0; i < first.Pending.Count; i++) { Tick(); if (!first.Pending[i].SameProvenance(second.Pending[i])) { return false; } }
                return true;
            }
            void Emit(State state)
            {
                if (declarations.Count >= 100000) { throw new GuardedAnalysisException(GuardedAnalysisStatus.BudgetExceeded, "Guarded structural declaration budget exceeded."); }
                declarations.Add(new GuardedStructuralDeclaration(eventOrdinal++, state.Scopes.Count == 0 ? -1 : state.Scopes[state.Scopes.Count - 1], state.Condition, state.Pending.AsReadOnly(), state.PendingInstance));
                state.Pending = new List<MacroToken>(); state.PendingInstance = ""; state.InitializerContinuation = false;
            }
            void Consume(State state, IReadOnlyList<MacroToken> tokens, string instance, bool? feasibility)
            {
                foreach (var token in tokens)
                {
                    Tick();
                    if (state.Pending.Count >= 16384) { throw new GuardedAnalysisException(GuardedAnalysisStatus.BudgetExceeded, "Guarded structural pending token cap exceeded (pending=" + state.Pending.Count + ", limit=16384, work=" + work + ")."); }
                    if (state.Closure != "")
                    {
                        string closedKind = state.Closure; state.Closure = "";
                        if (token.Text == ";") { continue; }
                        if (closedKind == "struct") { throw new GuardedAnalysisException(GuardedAnalysisStatus.Unsupported, "Struct terminator or postdeclarator is unsupported."); }
                    }
                    if (token.Text == "}" && state.Braces == 0)
                    {
                        if (state.Pending.Count != 0 || state.Scopes.Count == 0) { throw new GuardedAnalysisException(GuardedAnalysisStatus.Unsupported, "Unmatched guarded aggregate close at " + token.Uri + ":" + token.Span.Start + " (pending=" + string.Join(" ", state.Pending.Select(t => t.Text)) + ", feasibility=" + (feasibility?.ToString() ?? "unknown") + ", condition=" + state.Condition.Id + ", atoms=" + string.Join(" | ", arena.AtomIdentities(state.Condition, 40)) + ")."); }
                        var closed = scopes[state.Scopes[state.Scopes.Count - 1]];
                        if (closed.Closing != null && !closed.Closing.SameProvenance(token)) { throw new GuardedAnalysisException(GuardedAnalysisStatus.Unsupported, "Conditional aggregate closing origins differ."); }
                        closed.Closing = token;
                        state.Closure = closed.Kind;
                        state.Scopes.RemoveAt(state.Scopes.Count - 1); continue;
                    }
                    if (state.Pending.Count == 0) { state.PendingInstance = instance; }
                    state.Pending.Add(token);
                    peakPending = Math.Max(peakPending, state.Pending.Count);
                    if (token.Text == "(") { state.Parentheses++; }
                    else if (token.Text == ")") { state.Parentheses--; }
                    else if (token.Text == "[") { state.Brackets++; }
                    else if (token.Text == "]") { state.Brackets--; }
                    if (state.Parentheses < 0 || state.Brackets < 0 || state.Parentheses > 64 || state.Brackets > 64)
                    { throw new GuardedAnalysisException(GuardedAnalysisStatus.Unsupported, "Invalid guarded declaration delimiters."); }
                    if (token.Text == "{")
                    {
                        bool declarationInitializer = false;
                        if (state.Braces == 0)
                        {
                            int parentheses = 0, brackets = 0;
                            foreach (var pending in state.Pending)
                            {
                                Tick();
                                if (pending.Text == "(") { parentheses++; }
                                else if (pending.Text == ")") { parentheses--; }
                                else if (pending.Text == "[") { brackets++; }
                                else if (pending.Text == "]") { brackets--; }
                                else if (pending.Text == "=" && parentheses == 0 && brackets == 0) { declarationInitializer = true; }
                            }
                        }
                        if (declarationInitializer)
                        {
                            // An initializer close is not a declaration terminator. Retain all
                            // original tokens through the semicolon for parser validation,
                            // including nested lists and subsequent comma declarators.
                            state.InitializerContinuation = true;
                        }
                        if (state.Braces == 0 && state.Parentheses == 0 && state.Pending.Count >= 2 && (state.Pending[0].Text == "cbuffer" || state.Pending[0].Text == "struct"))
                        {
                            int parent = state.Scopes.Count == 0 ? -1 : state.Scopes[state.Scopes.Count - 1];
                            var header = state.Pending.ToList();
                            var scope = scopes.FirstOrDefault(s => HeaderMatches(s, parent, instance, header));
                            if (scope == null)
                            {
                                if (scopes.Count >= 4096) { throw new GuardedAnalysisException(GuardedAnalysisStatus.BudgetExceeded, "Guarded scope budget exceeded."); }
                                scope = new GuardedScopeRecord(scopes.Count, parent, header[0].Text, header.AsReadOnly(), instance, state.Condition, eventOrdinal++); scopes.Add(scope);
                            }
                            else { scope.Condition = arena.Or(scope.Condition, state.Condition); }
                            state.Scopes.Add(scope.Id); state.Pending.Clear(); state.PendingInstance = "";
                            if (state.Scopes.Count > 64) { throw new GuardedAnalysisException(GuardedAnalysisStatus.BudgetExceeded, "Guarded scope nesting budget exceeded."); }
                            continue;
                        }
                        state.Braces++;
                    }
                    else if (token.Text == "}") { state.Braces--; }
                    if (state.Braces < 0 || state.Braces > 64) { throw new GuardedAnalysisException(GuardedAnalysisStatus.Unsupported, "Invalid guarded body delimiters."); }
                    if (state.Parentheses == 0 && state.Brackets == 0 && state.Braces == 0 && (token.Text == ";" || token.Text == "}" && !state.InitializerContinuation)) { Emit(state); }
                }
            }
            try
            {
                if (limitations.Count != 0) { return new GuardedStructure(scopes, declarations, limitations) { Status = input.Status == GuardedAnalysisStatus.Accepted ? GuardedAnalysisStatus.Unsupported : input.Status }; }
                foreach (var original in input.Output.Fragments)
                {
                    var fragment = definitionDomain == null ? original : new ConditionalOutputFragment(arena.And(original.Condition, definitionDomain), original.Tokens, original.IncludeInstance, original.MacroVersion);
                    if (ReferenceEquals(fragment.Condition, arena.False)) { continue; }
                    // Small lexical chunks keep independent field macros local. Pending
                    // expanded syntax is held by the structural frontier, not discarded.
                    var chunks = new List<MacroToken>(); int parentheses = 0;
                    var slices = new List<IReadOnlyList<MacroToken>>();
                    foreach (var token in fragment.Tokens)
                    {
                        cancellation.ThrowIfCancellationRequested(); chunks.Add(token);
                        if (token.Text == "(") { parentheses++; } else if (token.Text == ")") { parentheses--; }
                        if (token.Text == ";" && parentheses == 0) { slices.Add(chunks.AsReadOnly()); chunks = new List<MacroToken>(); }
                    }
                    if (chunks.Count != 0) { slices.Add(chunks.AsReadOnly()); }
                    foreach (var slice in slices)
                    {
                        var expanded = GuardedExpansion.Expand(new ConditionalOutputFragment(fragment.Condition, slice, fragment.IncludeInstance, fragment.MacroVersion), input.Macros, arena, cancellation);
                        if (expanded.Limitations.Count != 0) { details.AddRange(expanded.RejectionDetails.Take(16)); status = expanded.Status; limitations.AddRange(expanded.Limitations); throw new GuardedAnalysisException(expanded.Status, "Guarded structural expansion incomplete."); }
                        var next = new List<State>();
                        foreach (var state in frontier)
                        {
                            var skipped = arena.And(state.Condition, arena.Not(fragment.Condition));
                            bool hasSkipped = arena.IsSatisfiable(skipped, cancellation, 32) != false;
                            if (hasSkipped) { next.Add(Fork(state, skipped)); }
                            foreach (var alternative in expanded.Alternatives)
                            {
                                var condition = arena.And(state.Condition, alternative.Condition);
                                bool? feasibility = arena.IsSatisfiable(condition, cancellation, 32);
                                if (feasibility == false) { continue; }
                                State consumed;
                                if (frontier.Count == 1 && expanded.Alternatives.Count == 1 && !hasSkipped)
                                {
                                    // The old frontier is retired below and no other successor can
                                    // observe this state. Emit detaches Pending before further writes;
                                    // scope headers are copied, so published read-only lists stay stable.
                                    avoidedCopyWork += 1 + state.Scopes.Count + state.Pending.Count;
                                    consumed = state; consumed.Condition = condition;
                                }
                                else { consumed = Fork(state, condition); }
                                Consume(consumed, alternative.Tokens, fragment.IncludeInstance, feasibility); next.Add(consumed);
                            }
                        }
                        frontier = new List<State>();
                        foreach (var state in next)
                        {
                            var equivalent = frontier.FirstOrDefault(s => Equivalent(s, state));
                            if (equivalent == null) { frontier.Add(state); } else { equivalent.Condition = arena.Or(equivalent.Condition, state.Condition); }
                        }
                        if (frontier.Count > 32) { throw new GuardedAnalysisException(GuardedAnalysisStatus.BudgetExceeded, "Guarded structural frontier budget exceeded."); }
                    }
                }
                if (frontier.Any(s => s.Pending.Count != 0 || s.Scopes.Count != 0 || s.Braces != 0 || s.Parentheses != 0 || s.Brackets != 0 || s.Closure == "struct"))
                { status = GuardedAnalysisStatus.Incomplete; limitations.Add("Unfinished guarded structural continuation."); }
            }
            catch (GuardedAnalysisException error) { status = error.Status; limitations.Add(error.Message); }
            catch (InvalidOperationException error) { status = GuardedAnalysisStatus.Unsupported; limitations.Add(error.Message); }
            if (limitations.Count != 0) { declarations.Clear(); }
            return new GuardedStructure(scopes, declarations, limitations.Take(64).ToList()) { RejectionDetails = details.AsReadOnly(), Status = limitations.Count == 0 ? GuardedAnalysisStatus.Accepted : status == GuardedAnalysisStatus.Accepted ? GuardedAnalysisStatus.Unsupported : status,
                WorkCount = work, PeakPendingTokens = peakPending, StateCopies = copies, AvoidedCopyWork = avoidedCopyWork };
        }
    }
}
