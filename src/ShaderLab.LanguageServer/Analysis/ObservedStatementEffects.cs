using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.LanguageServer.Analysis
{
    // Abstract navigation evidence, not an expanded or physical syntax node. Definition
    // tokens never enter the host AST; successful effects only permit omission of an invocation.
    internal sealed class ObservedStatementEffects
    {
        private sealed record Head(HlslSource Source, HlslDirective Directive, int Start, int End, int SourceId);
        private readonly Dictionary<uint, List<Head>> heads = new();
        private readonly Action tick;
        private readonly Dictionary<int, TextSnapshot> sources = new();
        internal TextSnapshot Source(int id) => sources[id];
        internal ObservedStatementEffects(Action tick) { this.tick = tick; }
        internal static uint HashStep(uint hash, char c) => unchecked((hash ^ c) * 16777619);
        internal const uint HashStart = 2166136261;
        internal void Add(uint hash, HlslSource source, HlslDirective directive, int start, int end, int sourceId)
        {
            tick(); sources[sourceId] = source.Document;
            if (!heads.TryGetValue(hash, out var list)) { heads.Add(hash, list = new()); }
            list.Add(new(source, directive, start, end, sourceId));
        }
        private IEnumerable<Head> Find(string name)
        {
            uint hash = HashStart;
            foreach (char c in name) { tick(); hash = HashStep(hash, c); }
            tick(); if (!heads.TryGetValue(hash, out var list)) { yield break; }
            foreach (var head in list)
            {
                tick(); if (head.End - head.Start != name.Length) { continue; }
                bool equal = true;
                for (int i = 0; i < name.Length; i++) { tick(); if (head.Source.Document.Text[head.Start + i] != name[i]) { equal = false; break; } }
                if (equal) { yield return head; }
            }
        }
        internal bool HasHead(string name) => Find(name).Any();
        internal sealed record Argument(HlslToken Token, int Ordinal, IReadOnlyList<string> ObservedFormals);
        internal bool TryInvocation(HlslParseResult host, int start, int limit, CancellationToken cancellation, Action<int> charge,
            out TextSpan invocation, out List<(int Source, TextSpan Definition)> definitions, List<Argument>? arguments = null)
            => TryInvocationCore(host, start, limit, cancellation, charge, out invocation, out definitions, arguments, new HashSet<string>(StringComparer.Ordinal));
        private bool TryInvocationCore(HlslParseResult host, int start, int limit, CancellationToken cancellation, Action<int> charge,
            out TextSpan invocation, out List<(int Source, TextSpan Definition)> definitions, List<Argument>? arguments, HashSet<string> active)
        {
            invocation = default; definitions = new();
            cancellation.ThrowIfCancellationRequested();
            var tokens = host.Lex.Tokens;
            int i = start;
            if (i + 2 >= limit || tokens[i].Kind != HlslTokenKind.Identifier || tokens[i + 1].Text != "(") { return false; }
            string macro = tokens[i].Text;
            if (active.Count >= 16 || !active.Add(macro)) { return false; }
            try
            {
            var actuals = new List<string>();
            var actualTokens = new List<HlslToken>();
            var mappings = new List<List<string>>(); i += 2;
            // Initial actuals are inert bare names only. Member names in replacements are
            // independently checked as dependencies, despite their syntactic member position.
            while (i < limit && tokens[i].Text != ")")
            {
                tick(); if (tokens[i].Kind != HlslTokenKind.Identifier) { return false; }
                actualTokens.Add(tokens[i]); mappings.Add(new());
                actuals.Add(tokens[i++].Text);
                if (i < limit && tokens[i].Text == ",") { i++; if (i >= limit || tokens[i].Text == ")") { return false; } }
                else { break; }
            }
            if (i >= limit || tokens[i].Text != ")") { return false; }
            i++; if (i < limit && tokens[i].Text == ";") { i++; }
            for (int p = start; p < i; p++)
            { tick(); if (tokens[p].IsMissing || tokens[p].Kind == HlslTokenKind.Bad || !tokens[p].BranchPath.SequenceEqual(tokens[start].BranchPath)) { return false; } }
            foreach (string actual in actuals)
            {
                if (!Find(actual).Any()) { continue; }
                if (arguments != null || active.Count == 1 || !SummarizeObjectValue(actual, cancellation, charge, active, definitions)) { return false; }
            }
            bool seen = false;
            foreach (var head in Find(macro))
            {
                seen = true;
                var directiveLex = HlslLexer.LexNavigationReplacement(new HlslSource(head.Source.Document, head.Directive.ArgumentsSpan), tick, cancellation);
                if (directiveLex == null || directiveLex.Diagnostics.Count != 0) { return false; }
                charge(directiveLex.Tokens.Count);
                var parts = directiveLex.Tokens.Where(t => t.Kind != HlslTokenKind.EndOfFile).ToArray();
                foreach (var part in parts) { foreach (char c in part.Text) { tick(); } }
                int p = 0;
                bool Take(string text) { tick(); return p < parts.Length && parts[p++].Text == text; }
                if (parts.Length < 4 || !Take(macro) || parts[0].Span.End != parts[1].Span.Start || !Take("(")) { return false; }
                var formals = new HashSet<string>(StringComparer.Ordinal);
                var orderedFormals = new List<string>();
                while (p < parts.Length && parts[p].Text != ")")
                {
                    tick(); if (parts[p].Kind != HlslTokenKind.Identifier || !formals.Add(parts[p++].Text)) { return false; }
                    orderedFormals.Add(parts[p - 1].Text);
                    if (p < parts.Length && parts[p].Text == ",") { p++; if (p >= parts.Length || parts[p].Text == ")") { return false; } }
                    else { break; }
                }
                if (!Take(")") || formals.Count != actuals.Count) { return false; }
                if (p == parts.Length)
                {
                    // An observed empty function-like replacement has no lexical effects.
                    // Its erased arguments are not reference origins and must not be bound.
                    if (arguments != null) { return false; }
                    definitions.Add((head.SourceId, head.Directive.Token.Span));
                    continue;
                }
                int replacement = p;
                if (arguments != null)
                {
                    for (int ordinal = 0; ordinal < orderedFormals.Count; ordinal++)
                    {
                        tick(); bool used = false;
                        foreach (var part in parts.Skip(replacement))
                        { tick(); if (part.Kind == HlslTokenKind.Identifier && part.Text == orderedFormals[ordinal]) { used = true; } }
                        if (!used) { return false; }
                        mappings[ordinal].Add(orderedFormals[ordinal]);
                    }
                }
                // A pure forwarding replacement may omit its terminator; validate the
                // original nested invocation recursively, not a substituted/generated AST.
                if (arguments == null && parts[replacement].Kind == HlslTokenKind.Identifier && Find(parts[replacement].Text).Any() &&
                    replacement + 1 < parts.Length && parts[replacement + 1].Text == "(")
                {
                    var nestedParse = HlslParser.Parse(directiveLex, cancellation);
                    if (!TryInvocationCore(nestedParse, replacement, parts.Length, cancellation, charge, out var nestedSite, out var nestedDefinitions, null, active) ||
                        nestedSite.End != parts[^1].Span.End) { return false; }
                    definitions.AddRange(nestedDefinitions);
                    definitions.Add((head.SourceId, head.Directive.Token.Span));
                    continue;
                }
                var replacementSource = new HlslSource(head.Source.Document, new TextSpan(parts[replacement].Span.Start, parts[^1].Span.End - parts[replacement].Span.Start));
                if (arguments == null && SummarizeClosedEffect(replacementSource, formals, cancellation, charge, active, definitions))
                {
                    definitions.Add((head.SourceId, head.Directive.Token.Span));
                    continue;
                }
                foreach (var part in parts.Skip(replacement))
                {
                    tick(); if (part.IsMissing || part.Kind == HlslTokenKind.Bad || part.Kind == HlslTokenKind.Directive) { return false; }
                    if ((part.Kind == HlslTokenKind.Identifier || part.Kind == HlslTokenKind.Keyword) && !formals.Contains(part.Text) && Find(part.Text).Any()) { return false; }
                }
                // Parse only the original replacement slice as statements, with its actual
                // punctuation. No formal substitution or invented wrapper is performed.
                var source = new HlslSource(head.Source.Document, new TextSpan(parts[replacement].Span.Start, parts[^1].Span.End - parts[replacement].Span.Start));
                var parsed = HlslParser.ParseNavigationStatements(source, tick, cancellation);
                if (parsed == null || parsed.Root.Elements.OfType<HlslNode>().Count() != 1) { return false; }
                var statement = parsed.Root.Elements.OfType<HlslNode>().Single();
                if (!Statement(statement, 0, formals, false)) { return false; }
                definitions.Add((head.SourceId, head.Directive.Token.Span));
            }
            if (!seen) { return false; }
            invocation = new TextSpan(tokens[start].Span.Start, tokens[i - 1].Span.End - tokens[start].Span.Start);
            if (arguments != null)
            {
                for (int ordinal = 0; ordinal < actualTokens.Count; ordinal++)
                { tick(); arguments.Add(new(actualTokens[ordinal], ordinal, mappings[ordinal])); }
            }
            return true;
            }
            finally { active.Remove(macro); }
        }
        private bool SummarizeClosedEffect(HlslSource source, HashSet<string> formals, CancellationToken cancellation, Action<int> charge,
            HashSet<string> active, List<(int Source, TextSpan Definition)> definitions)
        {
            tick(); cancellation.ThrowIfCancellationRequested();
            if (active.Count >= 16) { return false; }
            var parsed = HlslParser.ParseNavigationStatements(source, tick, cancellation);
            if (parsed == null) { return false; }
            bool CheckExpression(HlslNode node)
            {
                tick(); cancellation.ThrowIfCancellationRequested();
                if (node.Kind == HlslNodeKind.NameExpression)
                {
                    var name = node.Elements.OfType<HlslToken>().SingleOrDefault();
                    return name != null && (formals.Contains(name.Text) || !Find(name.Text).Any());
                }
                if (node.Kind == HlslNodeKind.MemberExpression)
                {
                    if (node.Elements.Count != 3 || node.Elements[0] is not HlslNode owner || node.Elements[2] is not HlslToken member || Find(member.Text).Any()) { return false; }
                    return CheckExpression(owner);
                }
                if (node.Kind == HlslNodeKind.CallExpression && node.Elements.FirstOrDefault() is HlslNode callee && callee.Kind == HlslNodeKind.NameExpression && callee.Elements.FirstOrDefault() is HlslToken called && Find(called.Text).Any())
                {
                    if (formals.Contains(called.Text) || !active.Add(called.Text)) { return false; }
                    try
                    {
                        // Only bare-name actuals are accepted here. Their substitution cannot
                        // introduce delimiters; all replacement alternatives must be closed.
                        var actualNodes = node.Elements.OfType<HlslNode>().Skip(1).ToArray();
                        if (actualNodes.Any(a => a.Kind != HlslNodeKind.NameExpression)) { return false; }
                        bool seen = false;
                        foreach (var nested in Find(called.Text))
                        {
                            seen = true;
                            var lex = HlslLexer.LexNavigationReplacement(new HlslSource(nested.Source.Document, nested.Directive.ArgumentsSpan), tick, cancellation);
                            if (lex == null || lex.Diagnostics.Count != 0) { return false; }
                            charge(lex.Tokens.Count);
                            var tokens = lex.Tokens.Where(t => t.Kind != HlslTokenKind.EndOfFile).ToArray();
                            if (tokens.Length < 3 || tokens[0].Text != called.Text || tokens[1].Text != "(" || tokens[0].Span.End != tokens[1].Span.Start) { return false; }
                            int p = 2; var nestedFormals = new HashSet<string>(StringComparer.Ordinal);
                            while (p < tokens.Length && tokens[p].Text != ")")
                            {
                                tick(); if (tokens[p].Kind != HlslTokenKind.Identifier || !nestedFormals.Add(tokens[p++].Text)) { return false; }
                                if (p < tokens.Length && tokens[p].Text == ",") { p++; if (p == tokens.Length || tokens[p].Text == ")") { return false; } } else break;
                            }
                            if (p >= tokens.Length || tokens[p++].Text != ")" || nestedFormals.Count != actualNodes.Length) { return false; }
                            if (p == tokens.Length) { return false; } // Empty expression cannot be used as a call argument/value.
                            var slice = new HlslSource(nested.Source.Document, new TextSpan(tokens[p].Span.Start, tokens[^1].Span.End - tokens[p].Span.Start));
                            // In expression position a statement/block replacement is never
                            // admissible, even if it would be closed as a standalone effect.
                            if (!SummarizeExpression(slice, nestedFormals, cancellation, charge, active, definitions)) { return false; }
                            definitions.Add((nested.SourceId, nested.Directive.Token.Span));
                        }
                        return seen;
                    }
                    finally { active.Remove(called.Text); }
                }
                if (node.Kind != HlslNodeKind.CallExpression && node.Kind != HlslNodeKind.NameExpression && node.Kind != HlslNodeKind.LiteralExpression &&
                    node.Kind != HlslNodeKind.AssignmentExpression && node.Kind != HlslNodeKind.BinaryExpression && node.Kind != HlslNodeKind.ParenthesizedExpression && node.Kind != HlslNodeKind.CastExpression && node.Kind != HlslNodeKind.Type) { return false; }
                foreach (var element in node.Elements)
                {
                    tick();
                    if (element is HlslToken t && (t.IsMissing || t.Kind == HlslTokenKind.Bad || (t.Kind == HlslTokenKind.Identifier && Find(t.Text).Any()))) { return false; }
                    if (element is HlslNode child && !CheckExpression(child)) { return false; }
                }
                return true;
            }
            bool CheckStatement(HlslNode node)
            {
                tick();
                if (node.Kind == HlslNodeKind.Block)
                {
                    return node.Elements.OfType<HlslToken>().All(t => !t.IsMissing) && node.Elements.OfType<HlslNode>().All(CheckStatement);
                }
                return node.Kind == HlslNodeKind.ExpressionStatement && node.Elements.OfType<HlslToken>().All(t => !t.IsMissing) && node.Elements.OfType<HlslNode>().All(CheckExpression);
            }
            return parsed.Root.Elements.OfType<HlslNode>().Any() && parsed.Root.Elements.OfType<HlslNode>().All(CheckStatement);
        }
        private bool SummarizeObjectValue(string name, CancellationToken cancellation, Action<int> charge,
            HashSet<string> active, List<(int Source, TextSpan Definition)> definitions)
        {
            tick(); cancellation.ThrowIfCancellationRequested();
            if (active.Count >= 16 || !active.Add(name)) { return false; }
            try
            {
                bool seen = false;
                foreach (var head in Find(name))
                {
                    seen = true;
                    var lex = HlslLexer.LexNavigationReplacement(new HlslSource(head.Source.Document, head.Directive.ArgumentsSpan), tick, cancellation);
                    if (lex == null || lex.Diagnostics.Count != 0) { return false; }
                    charge(lex.Tokens.Count);
                    var parts = lex.Tokens.Where(t => t.Kind != HlslTokenKind.EndOfFile).ToArray();
                    // Only object-like definitions. A function-like spelling cannot act as
                    // an inert actual; empty replacements erase syntax and are rejected.
                    if (parts.Length < 2 || parts[0].Text != name || parts[1].Text == "(" && parts[0].Span.End == parts[1].Span.Start) { return false; }
                    if (!ValidateValueTokens(parts.Skip(1).ToArray(), new HashSet<string>(StringComparer.Ordinal), cancellation, charge, active, definitions)) { return false; }
                    definitions.Add((head.SourceId, head.Directive.Token.Span));
                }
                return seen;
            }
            finally { active.Remove(name); }
        }
        private bool ValidateValueTokens(HlslToken[] parts, HashSet<string> formals, CancellationToken cancellation, Action<int> charge,
            HashSet<string> active, List<(int Source, TextSpan Definition)> definitions, IReadOnlyDictionary<string, string>? actualNames = null)
        {
            int position = 0;
            bool Value(int depth)
            {
                tick(); cancellation.ThrowIfCancellationRequested();
                if (depth >= 16 || position >= parts.Length) { return false; }
                var first = parts[position++];
                if (first.Text == "(")
                {
                    if (!Value(depth + 1) || position >= parts.Length || parts[position++].Text != ")") { return false; }
                }
                else if (first.Kind == HlslTokenKind.Identifier || first.Kind == HlslTokenKind.Number)
                {
                    if (first.Kind == HlslTokenKind.Identifier && position < parts.Length && parts[position].Text == "(" && Find(first.Text).Any())
                    {
                        position++;
                        var helperActuals = new List<string>();
                        while (position < parts.Length && parts[position].Text != ")")
                        {
                            tick();
                            // Identifier-only actuals ensure token-pasted formals remain
                            // identifier fragments rather than arbitrary replacement text.
                            if (parts[position].Kind != HlslTokenKind.Identifier || Find(parts[position].Text).Any()) { return false; }
                            helperActuals.Add(parts[position++].Text);
                            if (position < parts.Length && parts[position].Text == ",") { position++; if (position == parts.Length || parts[position].Text == ")") { return false; } } else break;
                        }
                        if (position >= parts.Length || parts[position++].Text != ")" || !ValidateValueHelper(first.Text, helperActuals, cancellation, charge, active, definitions)) { return false; }
                    }
                    else if (first.Kind == HlslTokenKind.Identifier && position < parts.Length && parts[position].Text == "##")
                    {
                        // Bounded identifier-suffix construction only. The actual is a
                        // known bare identifier, not arbitrary replacement tokens; reject
                        // a constructed name that would require another macro expansion.
                        if (actualNames == null || !actualNames.TryGetValue(first.Text, out var actual)) { return false; }
                        position++;
                        if (position >= parts.Length || parts[position].Kind != HlslTokenKind.Identifier || formals.Contains(parts[position].Text)) { return false; }
                        string constructed = actual + parts[position++].Text;
                        foreach (char ignored in constructed) { tick(); }
                        if (Find(constructed).Any()) { return false; }
                    }
                    else if (first.Kind == HlslTokenKind.Identifier && !formals.Contains(first.Text) && Find(first.Text).Any() && !SummarizeObjectValue(first.Text, cancellation, charge, active, definitions)) { return false; }
                }
                else { return false; }
                while (position < parts.Length)
                {
                    tick(); string op = parts[position].Text;
                    if (op == ".")
                    {
                        position++;
                        if (position >= parts.Length || parts[position].Kind != HlslTokenKind.Identifier || !formals.Contains(parts[position].Text) && Find(parts[position].Text).Any()) { return false; }
                        position++;
                    }
                    else if (op == "[")
                    {
                        position++;
                        if (!Value(depth + 1) || position >= parts.Length || parts[position++].Text != "]") { return false; }
                    }
                    else { break; }
                }
                return true;
            }
            return Value(0) && position == parts.Length;
        }
        private bool ValidateValueHelper(string name, IReadOnlyList<string> actuals, CancellationToken cancellation, Action<int> charge,
            HashSet<string> active, List<(int Source, TextSpan Definition)> definitions)
        {
            if (active.Count >= 16 || !active.Add(name)) { return false; }
            try
            {
                bool seen = false;
                foreach (var head in Find(name))
                {
                    tick(); seen = true;
                    var lex = HlslLexer.LexNavigationReplacement(new HlslSource(head.Source.Document, head.Directive.ArgumentsSpan), tick, cancellation);
                    if (lex == null || lex.Diagnostics.Count != 0) { return false; }
                    charge(lex.Tokens.Count);
                    var parts = lex.Tokens.Where(t => t.Kind != HlslTokenKind.EndOfFile).ToArray();
                    if (parts.Length < 4 || parts[0].Text != name || parts[1].Text != "(" || parts[0].Span.End != parts[1].Span.Start) { return false; }
                    int p = 2; var formals = new HashSet<string>(StringComparer.Ordinal);
                    var ordered = new List<string>();
                    while (p < parts.Length && parts[p].Text != ")")
                    {
                        tick(); if (parts[p].Kind != HlslTokenKind.Identifier || !formals.Add(parts[p++].Text)) { return false; }
                        ordered.Add(parts[p - 1].Text);
                        if (p < parts.Length && parts[p].Text == ",") { p++; if (p == parts.Length || parts[p].Text == ")") { return false; } } else break;
                    }
                    if (p >= parts.Length || parts[p++].Text != ")" || formals.Count != actuals.Count || p == parts.Length ||
                        !ValidateValueTokens(parts.Skip(p).ToArray(), formals, cancellation, charge, active, definitions,
                            ordered.Select((formal, ordinal) => (formal, actual: actuals[ordinal])).ToDictionary(pair => pair.formal, pair => pair.actual, StringComparer.Ordinal))) { return false; }
                    definitions.Add((head.SourceId, head.Directive.Token.Span));
                }
                return seen;
            }
            finally { active.Remove(name); }
        }
        private bool SummarizeExpression(HlslSource source, HashSet<string> formals, CancellationToken cancellation, Action<int> charge,
            HashSet<string> active, List<(int Source, TextSpan Definition)> definitions)
        {
            var expression = HlslParser.ParseNavigationExpression(source, tick, cancellation);
            if (expression == null) { return false; }
            // Value helpers are limited to original inert member/name/numeric syntax.
            // No calls or declaration-shaped replacements can be certified as a value.
            var pending = new Stack<HlslNode>(); pending.Push(expression);
            while (pending.Count > 0)
            {
                tick(); var node = pending.Pop();
                if (node.Kind != HlslNodeKind.NameExpression && node.Kind != HlslNodeKind.MemberExpression && node.Kind != HlslNodeKind.LiteralExpression && node.Kind != HlslNodeKind.ParenthesizedExpression) { return false; }
                foreach (var element in node.Elements)
                {
                    tick();
                    if (element is HlslToken t && (t.IsMissing || t.Kind == HlslTokenKind.Bad || !formals.Contains(t.Text) && Find(t.Text).Any())) { return false; }
                    if (element is HlslNode child) { pending.Push(child); }
                }
            }
            return true;
        }
        private bool Statement(HlslNode node, int depth, HashSet<string> formals, bool branchBlock)
        {
            tick(); if (depth > 32) { return false; }
            var children = node.Elements.OfType<HlslNode>().ToArray();
            switch (node.Kind)
            {
                case HlslNodeKind.AttributedStatement:
                    if (children.Length < 2 || children[^1].Kind != HlslNodeKind.IfStatement) { return false; }
                    foreach (var attribute in children.Take(children.Length - 1))
                    {
                        tick(); if (attribute.Kind != HlslNodeKind.Attribute || attribute.Elements.Count != 3 ||
                            attribute.Elements[0] is not HlslToken a || a.Text != "[" || attribute.Elements[1] is not HlslToken name || name.Text != "branch" ||
                            attribute.Elements[2] is not HlslToken b || b.Text != "]") { return false; }
                    }
                    return Statement(children[^1], depth + 1, formals, branchBlock);
                case HlslNodeKind.IfStatement:
                    // Require explicit closed blocks on both sides; an else-if is itself
                    // a complete if with closed branch blocks. No dangling else capture.
                    if (node.Elements.Count != 5 && node.Elements.Count != 7) { return false; }
                    if ( node.Elements[0] is not HlslToken keyword || keyword.Text != "if" ||
                        node.Elements[1] is not HlslToken left || left.Text != "(" || node.Elements[2] is not HlslNode condition ||
                        node.Elements[3] is not HlslToken right || right.Text != ")" || node.Elements[4] is not HlslNode yes || yes.Kind != HlslNodeKind.Block) { return false; }
                    if (node.Elements.Count == 5) { return Expression(condition, formals) && Statement(yes, depth + 1, formals, true); }
                    if (node.Elements[5] is not HlslToken otherwise || otherwise.Text != "else" || node.Elements[6] is not HlslNode no ||
                        no.Kind != HlslNodeKind.Block && no.Kind != HlslNodeKind.IfStatement) { return false; }
                    return Expression(condition, formals) && Statement(yes, depth + 1, formals, true) && Statement(no, depth + 1, formals, true);
                case HlslNodeKind.Block:
                    if (!branchBlock) { return false; }
                    foreach (var child in children) { if (!Statement(child, depth + 1, formals, true)) { return false; } }
                    return true;
                case HlslNodeKind.Declaration:
                    if (!branchBlock || node.Elements.Count != 5 || node.Elements[0] is not HlslNode typeNode || typeNode.Kind != HlslNodeKind.Type ||
                        node.Elements[1] is not HlslToken declared || declared.Kind != HlslTokenKind.Identifier || formals.Contains(declared.Text) ||
                        node.Elements[2] is not HlslToken equals || equals.Text != "=" || node.Elements[3] is not HlslNode initializer ||
                        node.Elements[4] is not HlslToken terminator || terminator.Text != ";") { return false; }
                    var type = typeNode.Elements;
                    if (type.Count != 1 || type[0] is not HlslToken t || t.Text != "float") { return false; }
                    return Expression(initializer, formals);
                case HlslNodeKind.ExpressionStatement:
                    if (children.Length != 1) { return false; }
                    if (!branchBlock && children[0].Kind != HlslNodeKind.CallExpression) { return false; }
                    return Expression(children[0], formals);
                default: return false;
            }
        }
        private bool Expression(HlslNode node, HashSet<string> formals)
        {
            tick();
            switch (node.Kind)
            {
                case HlslNodeKind.NameExpression: case HlslNodeKind.LiteralExpression: break;
                case HlslNodeKind.CallExpression:
                    if (node.Elements.Count == 0 || node.Elements[0] is not HlslNode callee || callee.Kind != HlslNodeKind.NameExpression ||
                        callee.Elements[0] is not HlslToken name || formals.Contains(name.Text)) { return false; }
                    break;
                case HlslNodeKind.MemberExpression: case HlslNodeKind.AssignmentExpression:
                case HlslNodeKind.BinaryExpression: case HlslNodeKind.ParenthesizedExpression: break;
                default: return false;
            }
            foreach (var element in node.Elements)
            {
                tick();
                if (element is HlslToken token && (token.IsMissing || token.Kind == HlslTokenKind.Bad)) { return false; }
                if (element is HlslNode child && !Expression(child, formals)) { return false; }
            }
            return true;
        }
    }
}
