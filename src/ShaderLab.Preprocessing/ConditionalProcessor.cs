using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.Preprocessing
{
    public sealed class ConditionalCandidate
    {
        public ConditionalCandidate(MacroEnvironment environment, List<MacroToken> tokens, List<string> conditions)
        { Environment = environment; Output = tokens; Conditions = conditions.AsReadOnly(); }
        public MacroEnvironment Environment { get; }
        internal List<MacroToken> Output { get; }
        public IReadOnlyList<MacroToken> Tokens { get { return Output.AsReadOnly(); } }
        public IReadOnlyList<string> Conditions { get; }
    }
    public sealed class ConditionalResult
    {
        public ConditionalResult(List<ConditionalCandidate> candidates, List<string> limitations) { Candidates = candidates.AsReadOnly(); Limitations = limitations.AsReadOnly(); }
        public IReadOnlyList<ConditionalCandidate> Candidates { get; }
        public IReadOnlyList<string> Limitations { get; }
    }
    public static class ConditionalProcessor
    {
        private sealed class GuardBox { public string? Guard; }
        private static readonly ConditionalWeakTable<TextSnapshot, GuardBox> WholeFileGuardCache = new();

        public static string? WholeFileGuard(HlslSource source, CancellationToken cancellation = default)
        {
            bool fullDoc = source.ContentSpan.Start == 0 && source.ContentSpan.Length == source.Document.Length;
            if (fullDoc && WholeFileGuardCache.TryGetValue(source.Document, out var cached))
            {
                cancellation.ThrowIfCancellationRequested();
                return cached.Guard;
            }
            string? result = ComputeWholeFileGuard(source, cancellation);
            if (fullDoc) { WholeFileGuardCache.AddOrUpdate(source.Document, new GuardBox { Guard = result }); }
            return result;
        }

        private static string? ComputeWholeFileGuard(HlslSource source, CancellationToken cancellation)
        {
            var logical = new SplicedSource(source.Document.Text, source.ContentSpan.Start, source.ContentSpan.Length, cancellation);
            var lex = HlslLexer.Lex(HlslSource.FromDocument(new TextSnapshot(logical.Text, source.Document.Version)), cancellation);
            if (lex.Diagnostics.Count != 0 || lex.Directives.Count < 3 || lex.Tokens.Count < 4 ||
                !ReferenceEquals(lex.Tokens[0], lex.Directives[0].Token) || !ReferenceEquals(lex.Tokens[1], lex.Directives[1].Token) ||
                lex.Directives[0].Name != "ifndef" || lex.Directives[1].Name != "define" ||
                !ReferenceEquals(lex.Tokens[lex.Tokens.Count - 2], lex.Directives[lex.Directives.Count - 1].Token)) { return null; }
            string guard = logical.Text.Substring(lex.Directives[0].ArgumentsSpan.Start, lex.Directives[0].ArgumentsSpan.Length).Trim();
            string definition = logical.Text.Substring(lex.Directives[1].ArgumentsSpan.Start, lex.Directives[1].ArgumentsSpan.Length).Trim();
            if (!MacroEnvironment.Identifier(guard) || guard != definition) { return null; }
            int nesting = 0;
            for (int i = 0; i < lex.Directives.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                string name = lex.Directives[i].Name;
                if (IsOpen(name)) { nesting++; }
                else if (name == "endif")
                { if (--nesting == 0) { return i == lex.Directives.Count - 1 ? guard : null; } if (nesting < 0) { return null; } }
                else if (nesting == 1 && (name == "else" || name == "elif")) { return null; }
            }
            return null;
        }
        public static ConditionalResult Process(HlslSource source, string uri, MacroEnvironment? initial = null, bool undefinedIsZero = false, CancellationToken cancellation = default, Func<MacroEnvironment, IReadOnlyList<MacroToken>, MacroExpansionResult>? include = null, Func<MacroEnvironment, IReadOnlyList<MacroToken>, ConditionalResult>? conditionalInclude = null, DefineContinuationPolicy defineContinuationPolicy = DefineContinuationPolicy.Strict)
        {
            var directives = ConditionalDirective.Read(source, uri, cancellation, out List<string> limitations, out _, defineContinuationPolicy);
            var states = new List<ConditionalCandidate> { new ConditionalCandidate((initial ?? new MacroEnvironment()).Fork(), new List<MacroToken>(), new List<string>()) };
            int work = 0; long characters = 0; long outputs = 0; bool exhausted = false;
            List<ConditionalCandidate> Execute(int start, int end, List<ConditionalCandidate> input, int depth)
            {
                cancellation.ThrowIfCancellationRequested();
                if (exhausted) { return new List<ConditionalCandidate>(); }
                if (depth >= 32 || ++work > 512) { exhausted = true; if (limitations.Count < 64) { limitations.Add("Conditional execution budget exceeded."); } return new List<ConditionalCandidate>(); }
                ConditionalDirective? opening = directives.FirstOrDefault(d => d.Token.Span.Start >= start && d.Token.Span.Start < end && IsOpen(d.Name));
                int prefixEnd = opening?.Token.Span.Start ?? end;
                ConditionalDirective? dependency = conditionalInclude == null ? null : directives.FirstOrDefault(d => d.Token.Span.Start >= start && d.Token.Span.Start < prefixEnd && (d.Name == "include" || d.Name == "include_with_pragmas"));
                if (dependency != null) { prefixEnd = dependency.Token.Span.Start; }
                foreach (var state in input)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if ((characters += prefixEnd - start) > 4 * 1024 * 1024)
                    { limitations.Add("Conditional input budget exceeded."); return new List<ConditionalCandidate>(); }
                    var result = state.Environment.Process(new HlslSource(source.Document, new TextSpan(start, prefixEnd - start)), uri, cancellation, 10000, include == null ? null : tokens => include(state.Environment, tokens), defineContinuationPolicy);
                    if ((outputs += result.Tokens.Count) > 100000)
                    { limitations.Add("Conditional output budget exceeded."); return new List<ConditionalCandidate>(); }
                    state.Output.AddRange(result.Tokens);
                    if (result.Limitations.Count != 0) { limitations.AddRange(result.Limitations.Take(Math.Max(0, 64 - limitations.Count))); return new List<ConditionalCandidate>(); }
                }
                if (dependency != null)
                {
                    List<ConditionalCandidate> includedStates = new List<ConditionalCandidate>();
                    foreach (var state in input)
                    {
                        string argument = dependency.Arguments;
                        var expanded = state.Environment.Expand(MacroEnvironment.Tokenize(argument, uri, cancellation), cancellation, 10000);
                        if (expanded.Limitations.Count != 0) { limitations.AddRange(expanded.Limitations); return new List<ConditionalCandidate>(); }
                        var included = conditionalInclude!(state.Environment, expanded.Tokens);
                        limitations.AddRange(included.Limitations.Take(Math.Max(0, 64 - limitations.Count)));
                        foreach (var candidate in included.Candidates)
                        {
                            var combined = new List<MacroToken>(state.Output); combined.AddRange(candidate.Tokens);
                            includedStates.Add(new ConditionalCandidate(candidate.Environment, combined, state.Conditions.Concat(candidate.Conditions).ToList()));
                            if (includedStates.Count > 32 || combined.Count > 100000) { limitations.Add("Include candidate budget exceeded."); return new List<ConditionalCandidate>(); }
                        }
                    }
                    return Execute(dependency.Token.Span.End, end, includedStates, depth);
                }
                if (opening == null) { return input; }
                List<ConditionalDirective> boundaries = new List<ConditionalDirective> { opening };
                int nesting = 0; ConditionalDirective? closing = null;
                foreach (var directive in directives)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (directive.Token.Span.Start <= opening.Token.Span.Start || directive.Token.Span.Start >= end) { continue; }
                    if (IsOpen(directive.Name)) { nesting++; }
                    else if (directive.Name == "endif")
                    { if (nesting == 0) { closing = directive; break; } nesting--; }
                    else if (nesting == 0 && (directive.Name == "elif" || directive.Name == "else")) { boundaries.Add(directive); }
                }
                if (closing == null) { limitations.Add("Missing conditional terminator."); return new List<ConditionalCandidate>(); }
                boundaries.Add(closing);
                List<ConditionalCandidate> merged = new List<ConditionalCandidate>();
                foreach (var state in input)
                {
                    bool possibleRemainder = true;
                    MacroEnvironment remainder = state.Environment.Fork();
                    for (int b = 0; b + 1 < boundaries.Count && possibleRemainder; b++)
                    {
                        var boundary = boundaries[b];
                        string argument = boundary.Arguments.Trim();
                        bool? condition;
                        var names = new List<string>();
                        string? key = null; bool inverted = false;
                        if (boundary.Name != "else")
                        {
                            string expression = boundary.Name == "ifdef" ? "defined(" + argument + ")" : boundary.Name == "ifndef" ? "!defined(" + argument + ")" : argument;
                            try
                            {
                                var parts = MacroEnvironment.Tokenize(expression, uri, cancellation).Select(t => t.Text).ToList();
                                int bangs = 0;
                                while (bangs < parts.Count && parts[bangs] == "!") { bangs++; }
                                if (bangs > 0 && ((parts.Count - bangs == 1 && !remainder.IsDefined(parts[bangs])) || (parts.Count - bangs == 4 && parts[bangs] == "defined" && parts[bangs + 1] == "(" && parts[parts.Count - 1] == ")")))
                                { inverted = bangs % 2 != 0; parts.RemoveRange(0, bangs); }
                                names.AddRange(parts.Where(MacroEnvironment.Identifier));
                                key = string.Join(" ", parts);
                            }
                            catch (ArgumentException) { key = null; }
                        }
                        if (boundary.Name == "else") { condition = true; }
                        else if (boundary.Name == "ifdef" || boundary.Name == "ifndef")
                        {
                            if (!MacroEnvironment.Identifier(argument)) { limitations.Add("Invalid conditional macro name."); return new List<ConditionalCandidate>(); }
                            condition = state.Environment.IsDefined(argument) ? true : undefinedIsZero || state.Environment.IsExplicitlyUndefined(argument) ? false : null;
                            if (boundary.Name == "ifndef") { condition = condition.HasValue ? !condition.Value : null; }
                        }
                        else { condition = ConditionalExpression.Evaluate(argument, state.Environment, undefinedIsZero, cancellation); }
                        string booleanText = boundary.Name == "ifdef" ? "defined(" + argument + ")" : boundary.Name == "ifndef" ? "!defined(" + argument + ")" : argument;
                        var boolean = boundary.Name == "else" ? null : BooleanCondition.Parse(booleanText, remainder, undefinedIsZero, cancellation);
                        if (!condition.HasValue && boolean != null) { condition = remainder.BooleanValue(boolean, cancellation); }
                        bool? assumed = key == null ? null : remainder.Assumption(key);
                        if (!condition.HasValue && assumed.HasValue) { condition = inverted ? !assumed.Value : assumed.Value; }
                        if (condition != false)
                        {
                            var conditions = state.Conditions.ToList(); conditions.Add(boundary.Name + " " + argument);
                            var fork = new ConditionalCandidate(remainder.Fork(), new List<MacroToken>(state.Output), conditions);
                            if (boolean != null) { fork.Environment.AssumeBoolean(boolean, true); }
                            if (key == null || fork.Environment.Assume(key, !inverted, names))
                            { merged.AddRange(Execute(boundary.Token.Span.End, boundaries[b + 1].Token.Span.Start, new List<ConditionalCandidate> { fork }, depth + 1)); }
                        }
                        if (condition == true) { possibleRemainder = false; }
                        else
                        {
                            if (boolean != null) { remainder.AssumeBoolean(boolean, false); }
                            if (key != null && !remainder.Assume(key, inverted, names)) { possibleRemainder = false; }
                        }
                        if (merged.Count >= 32)
                        {
                            merged = Compact(merged);
                            if (merged.Count >= 32) { exhausted = true; limitations.Add("Conditional candidate budget exceeded at " + uri + ":" + opening.Token.Span.Start + " (candidates=" + merged.Count + ")."); return new List<ConditionalCandidate>(); }
                        }
                    }
                    if (possibleRemainder) { merged.Add(new ConditionalCandidate(remainder, new List<MacroToken>(state.Output), state.Conditions.Concat(new[] { "no branch" }).ToList())); }
                }
                // Only identical token provenance and execution state can coalesce: never
                // join declarations from different branches into one unconditional scope.
                return Execute(closing.Token.Span.End, end, Compact(merged), depth);
            }
            if (limitations.Count == 0) { states = Execute(source.ContentSpan.Start, source.ContentSpan.End, states, 0); }
            else { states.Clear(); }
            if (exhausted) { states.Clear(); }
            return new ConditionalResult(states, limitations.Take(64).ToList());
        }
        private static List<ConditionalCandidate> Compact(List<ConditionalCandidate> candidates)
        {
            var result = new List<ConditionalCandidate>();
            foreach (var candidate in candidates)
            {
                var equivalent = result.FirstOrDefault(c => c.Environment.SameExecutionState(candidate.Environment) && c.Output.Count == candidate.Output.Count && c.Output.Zip(candidate.Output, (a, b) => a.SameProvenance(b)).All(equal => equal));
                if (equivalent == null) { result.Add(candidate); }
                else { equivalent.Environment.RetainCommonAssumptions(candidate.Environment); }
            }
            return result;
        }
        private static bool IsOpen(string name) { return name == "if" || name == "ifdef" || name == "ifndef"; }
    }
}
