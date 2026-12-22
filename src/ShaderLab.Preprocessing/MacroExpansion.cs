using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.Preprocessing
{
    public sealed class MacroToken
    {
        public MacroToken(string text, string uri, TextSpan span) : this(text, uri, span, Array.Empty<MacroOrigin>()) { }
        internal MacroToken(string text, string uri, TextSpan span, IReadOnlyList<MacroOrigin> origins, IReadOnlyList<TextSpan>? parts = null, TextSpan? logical = null)
        { Text = text; Uri = uri; Span = span; Origins = origins; SourceParts = parts ?? new[] { span }; LogicalSpan = logical ?? span; }
        internal static MacroToken Initial(string text) => new MacroToken(text, "", default) { HasPhysicalSource = false };
        public bool HasPhysicalSource { get; private set; } = true;
        public string Text { get; }
        public string Uri { get; }
        public TextSpan Span { get; }
        public IReadOnlyList<TextSpan> SourceParts { get; }
        internal TextSpan LogicalSpan { get; }
        public IReadOnlyList<MacroOrigin> Origins { get; }
        internal bool SameProvenance(MacroToken other)
        {
            return ReferenceEquals(this, other) || HasPhysicalSource == other.HasPhysicalSource && Text == other.Text && Uri == other.Uri && Span.Equals(other.Span)
                && LogicalSpan.Equals(other.LogicalSpan) && ActivePaste == other.ActivePaste
                && SourceParts.SequenceEqual(other.SourceParts) && Hidden.SetEquals(other.Hidden)
                && Origins.Count == other.Origins.Count && Origins.Zip(other.Origins, (a, b) => ReferenceEquals(a.Definition, b.Definition) && ReferenceEquals(a.Call, b.Call)).All(equal => equal);
        }
        internal bool ActivePaste { get; set; }
        internal HashSet<string> Hidden { get; } = new HashSet<string>(StringComparer.Ordinal);
    }
    public sealed class MacroOrigin
    {
        internal MacroOrigin(MacroToken definition, MacroToken call) { Definition = definition; Call = call; }
        public MacroToken Definition { get; }
        public MacroToken Call { get; }
    }
    public sealed class MacroDefinition
    {
        public MacroDefinition(MacroToken name, IEnumerable<MacroToken> replacement, IEnumerable<string>? parameters = null, bool variadic = false)
        {
            if (!MacroEnvironment.Identifier(name.Text)) { throw new ArgumentException("Invalid macro name."); }
            Name = name;
            Replacement = replacement.ToList().AsReadOnly();
            List<string>? names = parameters?.ToList();
            if (variadic)
            {
                if (names == null || names.Contains("__VA_ARGS__")) { throw new ArgumentException("Variadic macro requires fixed parameter list without reserved names."); }
                names.Add("__VA_ARGS__");
            }
            Parameters = names?.AsReadOnly();
            IsVariadic = variadic;
            if (Parameters != null && Parameters.Any(p => !MacroEnvironment.Identifier(p))) { throw new ArgumentException("Invalid macro parameter."); }
            if (Parameters != null && Parameters.Distinct(StringComparer.Ordinal).Count() != Parameters.Count) { throw new ArgumentException("Duplicate macro parameters."); }
            if (!variadic && Replacement.Any(t => t.Text == "__VA_ARGS__")) { throw new ArgumentException("__VA_ARGS__ requires a variadic macro."); }
            if (Replacement.Any(t => t.Text == "__VA_OPT__")) { throw new ArgumentException("__VA_OPT__ is not supported."); }
            if (Replacement.Count > 0 && (Replacement[0].Text == "##" || Replacement[Replacement.Count - 1].Text == "##")) { throw new ArgumentException("Token paste requires two operands."); }
            for (int i = 0; i < Replacement.Count; i++)
            {
                if (Replacement[i].Text == "##" && i > 0 && Replacement[i - 1].Text == "##") { throw new ArgumentException("Missing token paste operand."); }
                if (Replacement[i].Text == "#" && (Parameters == null || i + 1 == Replacement.Count || !Parameters.Contains(Replacement[i + 1].Text)))
                { throw new ArgumentException("Stringification requires a macro parameter."); }
            }
        }
        public bool IsVariadic { get; }
        public MacroToken Name { get; }
        public IReadOnlyList<MacroToken> Replacement { get; }
        public IReadOnlyList<string>? Parameters { get; }
    }
    public sealed class MacroExpansionResult
    {
        internal MacroExpansionResult(List<MacroToken> tokens, List<string> limitations) { Tokens = tokens.AsReadOnly(); Limitations = limitations.AsReadOnly(); }
        public IReadOnlyList<MacroToken> Tokens { get; }
        public IReadOnlyList<string> Limitations { get; }
    }
    /// <summary>Explicit per-entry environment; directives/condition execution belongs to the caller.</summary>
    public sealed class MacroEnvironment
    {
        private readonly Dictionary<string, MacroDefinition> definitions = new Dictionary<string, MacroDefinition>(StringComparer.Ordinal);
        private readonly HashSet<string> onceFiles = new HashSet<string>(StringComparer.Ordinal);
        public bool HasIncludedOnce(string uri) { return onceFiles.Contains(uri); }
        public void MarkIncludedOnce(string uri) { onceFiles.Add(uri); }
        private readonly HashSet<string> undefined = new HashSet<string>(StringComparer.Ordinal);
        public bool IsExplicitlyUndefined(string name) { return undefined.Contains(name); }
        internal HashSet<string>? ObservedExpansionNames { get; set; }
        private readonly List<(BooleanCondition Condition, bool Value)> booleanFacts = new List<(BooleanCondition, bool)>();
        internal bool? BooleanValue(BooleanCondition condition, CancellationToken cancellation)
        {
            var names = booleanFacts.SelectMany(f => f.Condition.Names()).Concat(condition.Names()).Distinct(StringComparer.Ordinal).Take(9).ToList();
            if (names.Count > 8) { return null; }
            bool yes = false, no = false;
            for (int bits = 0; bits < (1 << names.Count); bits++)
            {
                cancellation.ThrowIfCancellationRequested();
                var values = new Dictionary<string, bool>(StringComparer.Ordinal);
                for (int i = 0; i < names.Count; i++) { values.Add(names[i], (bits & (1 << i)) != 0); }
                if (!booleanFacts.All(f => f.Condition.Evaluate(values) == f.Value)) { continue; }
                if (condition.Evaluate(values)) { yes = true; } else { no = true; }
                if (yes && no) { return null; }
            }
            return yes ? true : no ? false : (bool?)null;
        }
        internal void AssumeBoolean(BooleanCondition condition, bool value)
        { if (booleanFacts.Count < 32) { booleanFacts.Add((condition, value)); } }
        private readonly Dictionary<string, bool> assumptions = new Dictionary<string, bool>(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> assumptionNames = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        internal bool? Assumption(string key) { return assumptions.TryGetValue(key, out bool value) ? value : (bool?)null; }
        internal bool Assume(string key, bool value, IEnumerable<string> names)
        {
            bool? previous = Assumption(key);
            if (previous.HasValue) { return previous.Value == value; }
            if (assumptions.Count >= 128) { return true; } // Conservative: forget new facts rather than reject a feasible path.
            assumptions.Add(key, value); assumptionNames.Add(key, new HashSet<string>(names, StringComparer.Ordinal)); return true;
        }
        private void Forget(string name)
        {
            // A replacement can depend transitively on another macro. Until dependency
            // versions are tracked, any mutation invalidates all expression facts.
            assumptions.Clear(); assumptionNames.Clear();
            booleanFacts.RemoveAll(f => f.Condition.DependsOn(name));
        }
        internal bool SameExecutionState(MacroEnvironment other)
        {
            return definitions.Count == other.definitions.Count && definitions.All(p => other.definitions.TryGetValue(p.Key, out MacroDefinition? value) && SameDefinition(value, p.Value))
                && undefined.SetEquals(other.undefined) && onceFiles.SetEquals(other.onceFiles);
        }
        private static bool SameDefinition(MacroDefinition left, MacroDefinition right)
        {
            return ReferenceEquals(left, right) || left.IsVariadic == right.IsVariadic && left.Name.SameProvenance(right.Name)
                && (left.Parameters == null ? right.Parameters == null : right.Parameters != null && left.Parameters.SequenceEqual(right.Parameters))
                && left.Replacement.Count == right.Replacement.Count && left.Replacement.Zip(right.Replacement, (a, b) => a.SameProvenance(b)).All(equal => equal);
        }
        internal void RetainCommonAssumptions(MacroEnvironment other)
        {
            booleanFacts.RemoveAll(f => !other.booleanFacts.Any(o => ReferenceEquals(o.Condition, f.Condition) && o.Value == f.Value));
            foreach (string key in assumptions.Keys.ToList())
            { if (other.Assumption(key) != assumptions[key]) { assumptions.Remove(key); assumptionNames.Remove(key); } }
        }
        public MacroEnvironment Fork()
        {
            var copy = new MacroEnvironment();
            foreach (var pair in definitions) { copy.definitions.Add(pair.Key, pair.Value); }
            copy.undefined.UnionWith(undefined);
            copy.onceFiles.UnionWith(onceFiles);
            copy.booleanFacts.AddRange(booleanFacts);
            foreach (var pair in assumptions) { copy.assumptions.Add(pair.Key, pair.Value); copy.assumptionNames.Add(pair.Key, new HashSet<string>(assumptionNames[pair.Key], StringComparer.Ordinal)); }
            return copy;
        }
        public bool IsDefined(string name) { return definitions.ContainsKey(name); }
        internal MacroDefinition? Definition(string name) { return definitions.TryGetValue(name, out var definition) ? definition : null; }
        public void Define(MacroDefinition definition) { Forget(definition.Name.Text); undefined.Remove(definition.Name.Text); definitions[definition.Name.Text] = definition; }
        public void Undefine(string name) { Forget(name); definitions.Remove(name); undefined.Add(name); }
        public static IReadOnlyList<MacroToken> Tokenize(string text, string uri, CancellationToken token = default)
        {
            SplicedSource spliced = new SplicedSource(text, 0, text.Length, token);
            var lex = HlslLexer.Lex(HlslSource.FromDocument(new TextSnapshot("x " + spliced.Text, 0)), token);
            if (lex.Tokens.Any(t => t.Kind == HlslTokenKind.Directive) || lex.Diagnostics.Count != 0) { throw new ArgumentException("Expected a valid directive-free token fragment."); }
            return lex.Tokens.Skip(1).Where(t => t.Kind != HlslTokenKind.EndOfFile).Select(t => spliced.Token(t.Text, uri, new TextSpan(t.Span.Start - 2, t.Span.Length))).ToList().AsReadOnly();
        }
        private static string Stringify(IReadOnlyList<MacroToken> tokens)
        {
            System.Text.StringBuilder text = new System.Text.StringBuilder();
            for (int i = 0; i < tokens.Count; i++)
            {
                if (i > 0 && (tokens[i - 1].Uri != tokens[i].Uri || tokens[i - 1].LogicalSpan.End != tokens[i].LogicalSpan.Start)) { text.Append(' '); }
                text.Append(tokens[i].Text);
            }
            return "\"" + text.ToString().Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }
        /// <summary>Executes unconditional define/undef directives. Stops before unsupported control/include directives.</summary>
        public MacroExpansionResult Process(HlslSource source, string uri, CancellationToken cancellation = default, int maximumSteps = 100000, Func<IReadOnlyList<MacroToken>, MacroExpansionResult>? include = null, DefineContinuationPolicy defineContinuationPolicy = DefineContinuationPolicy.Strict)
        {
            if (maximumSteps < 1) { throw new ArgumentOutOfRangeException(nameof(maximumSteps)); }
            SplicedSource spliced = new SplicedSource(source.Document.Text, source.ContentSpan.Start, source.ContentSpan.Length, cancellation, defineContinuationPolicy);
            var lex = HlslLexer.Lex(HlslSource.FromDocument(new TextSnapshot(spliced.Text, source.Document.Version)), cancellation);
            List<MacroToken> output = new List<MacroToken>();
            List<string> limitations = lex.Diagnostics.Select(d => d.Message).Take(64).ToList();
            if (limitations.Count != 0) { return new MacroExpansionResult(output, limitations); }
            List<MacroToken> chunk = new List<MacroToken>();
            int remaining = maximumSteps;
            int directiveIndex = 0;
            foreach (HlslToken token in lex.Tokens)
            {
                cancellation.ThrowIfCancellationRequested();
                if (--remaining < 0) { limitations.Add("Preprocessing budget exceeded."); break; }
                if (token.Kind != HlslTokenKind.Directive && token.Kind != HlslTokenKind.EndOfFile)
                { chunk.Add(spliced.Token(token.Text, uri, token.Span)); continue; }
                output.AddRange(ExpandCore(chunk, new HashSet<string>(StringComparer.Ordinal), 0, ref remaining, limitations, cancellation)); chunk.Clear();
                if (token.Kind == HlslTokenKind.EndOfFile) { break; }
                HlslDirective directive = lex.Directives[directiveIndex++];
                if (directive.Name == "pragma")
                {
                    string pragma = spliced.Text.Substring(directive.ArgumentsSpan.Start, directive.ArgumentsSpan.Length).Trim();
                    if (pragma == "once") { MarkIncludedOnce(uri); }
                    // Compilation pragmas do not change macro token output.
                    continue;
                }
                if ((directive.Name == "include" || directive.Name == "include_with_pragmas") && include != null)
                {
                    string argument = spliced.Text.Substring(directive.ArgumentsSpan.Start, directive.ArgumentsSpan.Length);
                    try
                    {
                        var tokens = Tokenize(argument, uri, cancellation).Select(t => spliced.Token(t.Text, uri, new TextSpan(directive.ArgumentsSpan.Start + t.LogicalSpan.Start, t.LogicalSpan.Length))).ToList();
                        var expanded = ExpandCore(tokens, new HashSet<string>(StringComparer.Ordinal), 0, ref remaining, limitations, cancellation);
                        if (limitations.Count != 0) { break; }
                        MacroExpansionResult included = include(expanded);
                        output.AddRange(included.Tokens); limitations.AddRange(included.Limitations);
                        if (included.Limitations.Count != 0) { break; }
                    }
                    catch (ArgumentException error) { limitations.Add(error.Message); break; }
                    continue;
                }
                if (directive.Name != "define" && directive.Name != "undef")
                { limitations.Add("Directive execution deferred: #" + directive.Name); break; }
                try
                {
                    string fragment = spliced.Text.Substring(directive.ArgumentsSpan.Start, directive.ArgumentsSpan.Length);
                    var raw = Tokenize(fragment, uri, cancellation).Select(t => spliced.Token(t.Text, uri, new TextSpan(directive.ArgumentsSpan.Start + t.LogicalSpan.Start, t.LogicalSpan.Length))).ToList();
                    if (raw.Count == 0 || !Identifier(raw[0].Text)) { throw new ArgumentException("Missing macro name."); }
                    MacroToken name = raw[0];
                    if (directive.Name == "undef")
                    { if (raw.Count != 1) { throw new ArgumentException("Unexpected undef arguments."); } Undefine(name.Text); continue; }
                    List<string>? parameters = null; int first = 1; bool variadic = false;
                    if (raw.Count > 1 && raw[1].Text == "(" && raw[1].LogicalSpan.Start == name.LogicalSpan.End)
                    {
                        parameters = new List<string>(); first = 2;
                        while (first < raw.Count && raw[first].Text != ")")
                        {
                            if (first + 2 < raw.Count && raw[first].Text == "." && raw[first + 1].Text == "." && raw[first + 2].Text == "." && raw[first].LogicalSpan.End == raw[first + 1].LogicalSpan.Start && raw[first + 1].LogicalSpan.End == raw[first + 2].LogicalSpan.Start)
                            { variadic = true; first += 3; break; }
                            if (raw[first].Text == "...") { variadic = true; first++; break; }
                            if (!Identifier(raw[first].Text)) { throw new ArgumentException("Unsupported macro parameter."); }
                            parameters.Add(raw[first++].Text);
                            if (first < raw.Count && raw[first].Text == ",") { first++; if (first == raw.Count || raw[first].Text == ")") { throw new ArgumentException("Missing parameter after comma."); } }
                            else { break; }
                        }
                        if (first == raw.Count || raw[first++].Text != ")") { throw new ArgumentException("Incomplete macro parameters."); }
                    }
                    Define(new MacroDefinition(name, raw.Skip(first), parameters, variadic));
                }
                catch (ArgumentException error) { limitations.Add(error.Message); break; }
            }
            return new MacroExpansionResult(output, limitations.Take(64).ToList());
        }
        internal static bool Identifier(string text)
        { return text.Length > 0 && (text[0] == '_' || char.IsLetter(text[0])) && text.All(c => c == '_' || char.IsLetterOrDigit(c)); }
        public MacroExpansionResult Expand(IReadOnlyList<MacroToken> input, CancellationToken token = default, int maximumSteps = 100000)
        {
            if (maximumSteps < 1) { throw new ArgumentOutOfRangeException(nameof(maximumSteps)); }
            List<string> limitations = new List<string>();
            int remaining = maximumSteps;
            List<MacroToken> expanded = ExpandCore(input, new HashSet<string>(StringComparer.Ordinal), 0, ref remaining, limitations, token);
            return new MacroExpansionResult(expanded, limitations.Take(64).ToList());
        }
        private List<MacroToken> ExpandCore(IReadOnlyList<MacroToken> input, HashSet<string> disabled, int depth, ref int remaining, List<string> limitations, CancellationToken cancellation)
        {
            List<MacroToken> output = new List<MacroToken>();
            List<MacroToken> pending = input.ToList();
            input = pending;
            for (int i = 0; i < input.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (--remaining < 0 || depth >= 64)
                { if (limitations.Count == 0) { limitations.Add("Macro expansion budget exceeded; output is incomplete."); } break; }
                MacroToken current = input[i];
                if (Identifier(current.Text)) { ObservedExpansionNames?.Add(current.Text); }
                if (!definitions.TryGetValue(current.Text, out MacroDefinition? macro) || disabled.Contains(current.Text) || current.Hidden.Contains(current.Text)) { output.Add(current); continue; }
                if (current.Hidden.Count >= 64)
                { if (limitations.Count == 0) { limitations.Add("Macro rescan depth exceeded; output is incomplete."); } break; }
                int start = i;
                Dictionary<string, List<MacroToken>> arguments = new Dictionary<string, List<MacroToken>>(StringComparer.Ordinal);
                Dictionary<string, List<MacroToken>> rawArguments = new Dictionary<string, List<MacroToken>>(StringComparer.Ordinal);
                if (macro.Parameters != null)
                {
                    if (i + 1 >= input.Count || input[i + 1].Text != "(") { output.Add(current); continue; }
                    int end = i + 2; int nesting = 0;
                    List<List<MacroToken>> values = new List<List<MacroToken>> { new List<MacroToken>() };
                    List<MacroToken> separators = new List<MacroToken>();
                    for (; end < input.Count; end++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (--remaining < 0) { break; }
                        string spelling = input[end].Text;
                        if (spelling == ")" && nesting == 0) { break; }
                        if (spelling == "," && nesting == 0) { separators.Add(input[end]); values.Add(new List<MacroToken>()); continue; }
                        if (spelling == "(") { nesting++; }
                        if (spelling == ")") { nesting--; }
                        values[values.Count - 1].Add(input[end]);
                    }
                    if (macro.Parameters.Count == 0 && values.Count == 1 && values[0].Count == 0) { values.Clear(); }
                    if (macro.IsVariadic && values.Count >= macro.Parameters.Count - 1)
                    {
                        int fixedCount = macro.Parameters.Count - 1;
                        List<MacroToken> tail = new List<MacroToken>();
                        for (int a = fixedCount; a < values.Count; a++)
                        {
                            if (a > fixedCount) { tail.Add(separators[a - 1]); }
                            tail.AddRange(values[a]);
                        }
                        values = values.Take(fixedCount).ToList(); values.Add(tail);
                    }
                    if (end == input.Count || remaining < 0 || values.Count != macro.Parameters.Count)
                    { limitations.Add("Incomplete or mismatched macro call: " + current.Text); output.Add(current); continue; }
                    HashSet<string> prescan = new HashSet<string>(StringComparer.Ordinal);
                    for (int n = 0; n < macro.Replacement.Count; n++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (--remaining < 0) { break; }
                        if ((n == 0 || macro.Replacement[n - 1].Text != "#" && macro.Replacement[n - 1].Text != "##") &&
                            (n + 1 == macro.Replacement.Count || macro.Replacement[n + 1].Text != "##"))
                        { prescan.Add(macro.Replacement[n].Text); }
                    }
                    for (int p = 0; p < values.Count && remaining >= 0; p++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (--remaining < 0) { break; }
                        rawArguments.Add(macro.Parameters[p], values[p]);
                        arguments.Add(macro.Parameters[p], prescan.Contains(macro.Parameters[p]) ? ExpandCore(values[p], disabled, depth + 1, ref remaining, limitations, cancellation) : values[p]);
                    }
                    if (remaining < 0) { limitations.Add("Macro argument analysis budget exceeded; output is incomplete."); break; }
                    i = end;
                }
                List<MacroToken> replacement = new List<MacroToken>();
                for (int r = 0; r < macro.Replacement.Count; r++)
                {
                    MacroToken item = macro.Replacement[r];
                    cancellation.ThrowIfCancellationRequested();
                    if (--remaining < 0) { if (limitations.Count == 0) { limitations.Add("Macro expansion budget exceeded; output is incomplete."); } break; }
                    if (item.Text == "#")
                    {
                        List<MacroToken> raw = rawArguments[macro.Replacement[++r].Text];
                        string spelling = Stringify(raw);
                        item = new MacroToken(spelling, current.Uri, current.Span);
                    }
                    if (macro.IsVariadic && item.Text == "," && r + 2 < macro.Replacement.Count && macro.Replacement[r + 1].Text == "##" && macro.Replacement[r + 2].Text == "__VA_ARGS__")
                    { limitations.Add("GNU comma swallowing is not supported."); }
                    bool adjacentPaste = (r > 0 && macro.Replacement[r - 1].Text == "##") || (r + 1 < macro.Replacement.Count && macro.Replacement[r + 1].Text == "##");
                    Dictionary<string, List<MacroToken>> selected = adjacentPaste ? rawArguments : arguments;
                    IEnumerable<MacroToken> substituted = selected.TryGetValue(item.Text, out List<MacroToken>? value)
                        ? value.Count == 0 && adjacentPaste ? new[] { new MacroToken("", current.Uri, current.Span) } : value
                        : new[] { item };
                    foreach (MacroToken source in substituted)
                    {
                        if (--remaining < 0) { if (limitations.Count == 0) { limitations.Add("Macro expansion budget exceeded; output is incomplete."); } break; }
                        List<MacroOrigin> origins = new List<MacroOrigin>(source.Origins);
                        foreach (MacroOrigin origin in current.Origins)
                        { if (origins.Count < 64 && !origins.Contains(origin)) { origins.Add(origin); } }
                        if (macro.Name.HasPhysicalSource)
                        {
                            if (origins.Count < 64) { origins.Add(new MacroOrigin(macro.Name, current)); }
                            else if (limitations.Count == 0) { limitations.Add("Macro provenance depth exceeded."); }
                        }
                        MacroToken location = source.HasPhysicalSource ? source : current;
                        MacroToken generated = new MacroToken(source.Text, location.Uri, location.Span, origins.AsReadOnly(), location.SourceParts, location.LogicalSpan);
                        // Only operators physically present in this replacement list are active.
                        generated.ActivePaste = ReferenceEquals(source, item) && item.Text == "##";
                        generated.Hidden.UnionWith(source.Hidden);
                        generated.Hidden.UnionWith(current.Hidden);
                        generated.Hidden.UnionWith(disabled);
                        generated.Hidden.Add(current.Text);
                        replacement.Add(generated);
                    }
                }
                for (int p = 1; p + 1 < replacement.Count; p++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (--remaining < 0) { limitations.Add("Macro paste budget exceeded; output is incomplete."); break; }
                    if (!replacement[p].ActivePaste) { continue; }
                    MacroToken left = replacement[p - 1]; MacroToken right = replacement[p + 1];
                    string pasted = left.Text + right.Text;
                    bool valid = pasted.Length == 0;
                    if (!valid)
                    {
                        try { var scanned = Tokenize(pasted, current.Uri, cancellation); valid = scanned.Count == 1 && scanned[0].Text == pasted; }
                        catch (ArgumentException) { valid = false; }
                    }
                    if (!valid) { limitations.Add("Invalid token paste: " + pasted); replacement.RemoveAt(p); p--; continue; }
                    MacroToken joined = new MacroToken(pasted, current.Uri, current.Span, left.Origins.Concat(right.Origins).Take(64).ToList().AsReadOnly());
                    joined.Hidden.UnionWith(left.Hidden); joined.Hidden.UnionWith(right.Hidden);
                    replacement.RemoveRange(p - 1, 3); replacement.Insert(p - 1, joined); p = Math.Max(0, p - 2);
                }
                replacement.RemoveAll(t => t.Text.Length == 0);
                pending.RemoveRange(start, i - start + 1);
                pending.InsertRange(start, replacement);
                i = start - 1;
            }
            return output;
        }
    }
}
