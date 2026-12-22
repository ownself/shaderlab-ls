using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.LanguageServer.Analysis
{
    // Observed physical common structure only; this is not macro expansion or ownership certification.
    internal sealed class MacroFunctionNavigation
    {
        private readonly HlslParseResult physical;
        private readonly HlslNode body;
        private readonly HlslToken name;
        private readonly int parameterStart;
        private readonly int parameterEnd;
        private readonly List<(HlslToken From, HlslToken To)> alternativeParameters = new();
        internal string Macro { get; }
        private MacroFunctionNavigation(HlslParseResult physical, HlslNode body, HlslToken macro, HlslToken name, int start, int end)
        { this.physical = physical; this.body = body; Macro = macro.Text; this.name = name; parameterStart = start; parameterEnd = end; }

        internal static MacroFunctionNavigation? Find(HlslParseResult parse, int offset, Action tick)
        {
            foreach (var element in parse.Root.Elements)
            {
                tick();
                if (element is not HlslNode body || body.Kind != HlslNodeKind.Block || !body.Span.Contains(offset)) { continue; }
                var tokens = parse.Lex.Tokens;
                int open = -1;
                for (int i = 0; i < tokens.Count; i++)
                { tick(); if (tokens[i].Span.Start == body.Span.Start) { open = i; break; } }
                if (open >= 1 && tokens[open - 1].Kind == HlslTokenKind.Directive)
                {
                    var alternative = FindAlternative(parse, body, open, tick);
                    if (alternative != null) { return alternative; }
                }
                if (open < 7 || tokens[open - 1].Text != ")") { return null; }
                int depth = 0, left = -1, comma = -1;
                for (int i = open - 1; i >= 0; i--)
                {
                    tick(); var token = tokens[i];
                    if (token.Kind == HlslTokenKind.Directive || token.IsMissing || token.BranchPath.Count != 0) { return null; }
                    if (token.Text == ")") { depth++; }
                    else if (token.Text == "(") { if (--depth == 0) { left = i; break; } }
                    else if (token.Text == "," && depth == 1) { if (comma != -1) { return null; } comma = i; }
                    else if (token.Text == ";" || token.Text == "{" || token.Text == "}") { return null; }
                }
                if (left < 1 || comma != left + 2 || comma + 1 >= open - 1 ||
                    tokens[left - 1].Kind != HlslTokenKind.Identifier || tokens[left + 1].Kind != HlslTokenKind.Identifier ||
                    tokens[left - 1].BranchPath.Count != 0) { return null; }
                // A wrapper must start at a physical compilation-unit boundary, not a recovered suffix.
                if (left > 1 && tokens[left - 2].Text != ";" && tokens[left - 2].Text != "}" && tokens[left - 2].Kind != HlslTokenKind.Directive)
                {
                    // Lossless recovery now keeps an opaque buffer end separate from the wrapper.
                    // Accept only the original standalone root token on an earlier line; envelope
                    // validity and observed macro heads are still checked by the navigation path.
                    var previous = tokens[left - 2]; bool standaloneEnd = false;
                    int previousLine = parse.Lex.Source.Document.GetPosition(previous.Span.Start).Line;
                    bool ownLine = left < 3 || parse.Lex.Source.Document.GetPosition(tokens[left - 3].Span.Start).Line < previousLine;
                    if (previous.Text == "CBUFFER_END" && previous.BranchPath.Count == 0 && ownLine &&
                        previousLine < parse.Lex.Source.Document.GetPosition(tokens[left - 1].Span.Start).Line)
                    {
                        foreach (var rootElement in parse.Root.Elements)
                        {
                            tick();
                            if (rootElement is HlslNode unknown && unknown.Kind == HlslNodeKind.Unknown && unknown.Elements.Count == 1 && ReferenceEquals(unknown.Elements[0], previous)) { standaloneEnd = true; }
                        }
                    }
                    if (!standaloneEnd) { return null; }
                }
                return new MacroFunctionNavigation(parse, body, tokens[left - 1], tokens[left + 1], comma + 1, open - 1);
            }
            return null;
        }

        private static MacroFunctionNavigation? FindAlternative(HlslParseResult parse, HlslNode body, int open, Action tick)
        {
            var tokens = parse.Lex.Tokens;
            var directives = parse.Lex.Directives.ToDictionary(d => d.Token.Span.Start);
            if (!directives.TryGetValue(tokens[open - 1].Span.Start, out var end) || end.Name != "endif" || tokens[open].BranchPath.Count != 0) { return null; }
            int separator = -1, beginning = -1;
            for (int i = open - 2; i >= 0 && open - i <= 256; i--)
            {
                tick();
                if (tokens[i].Text is "{" or "}" or ";") { return null; }
                if (tokens[i].Kind != HlslTokenKind.Directive) { continue; }
                if (!directives.TryGetValue(tokens[i].Span.Start, out var directive)) { return null; }
                if (separator < 0 && directive.Name == "else") { separator = i; continue; }
                if (separator >= 0 && directive.Name is "if" or "ifdef" or "ifndef") { beginning = i; break; }
                return null;
            }
            if (beginning < 0 || separator < 0 || beginning > 0 && tokens[beginning - 1].Text != "}" && tokens[beginning - 1].Text != ";" && tokens[beginning - 1].Kind != HlslTokenKind.Directive) { return null; }
            int ordinary = beginning + 1, macro = separator + 1;
            // Initial bounded case: one ordinary header and one two-argument wrapper,
            // both carrying exactly the same simple typed parameter. No synthesized tokens.
            if (macro + 7 != open - 1 || ordinary + 6 != separator && ordinary + 8 != separator ||
                tokens[ordinary + 2].Text != "(" || tokens[ordinary + 5].Text != ")" ||
                tokens[ordinary + 1].Kind != HlslTokenKind.Identifier ||
                tokens[macro].Kind != HlslTokenKind.Identifier || tokens[macro + 1].Text != "(" || tokens[macro + 3].Text != "," || tokens[macro + 6].Text != ")" ||
                tokens[macro + 2].Text != tokens[ordinary + 1].Text || tokens[macro + 4].Text != tokens[ordinary + 3].Text || tokens[macro + 5].Text != tokens[ordinary + 4].Text ||
                tokens[macro + 5].Kind != HlslTokenKind.Identifier) { return null; }
            if (ordinary + 8 == separator && (tokens[ordinary + 6].Text != ":" || tokens[ordinary + 7].Kind != HlslTokenKind.Identifier)) { return null; }
            if (tokens[ordinary].Kind != HlslTokenKind.Identifier && !BuiltinReturn(tokens[ordinary].Text) ||
                tokens[ordinary + 3].Kind != HlslTokenKind.Identifier && !BuiltinReturn(tokens[ordinary + 3].Text) ||
                tokens[ordinary + 4].Kind != HlslTokenKind.Identifier ||
                tokens[ordinary].BranchPath.Count != 1 || tokens[macro].BranchPath.Count != 1 ||
                tokens[ordinary].BranchPath.SequenceEqual(tokens[macro].BranchPath)) { return null; }
            for (int i = ordinary; i < separator; i++)
            { tick(); if (tokens[i].IsMissing || !tokens[i].BranchPath.SequenceEqual(tokens[ordinary].BranchPath)) { return null; } }
            for (int i = macro; i < open - 1; i++)
            { tick(); if (tokens[i].IsMissing || !tokens[i].BranchPath.SequenceEqual(tokens[macro].BranchPath)) { return null; } }
            var result = new MacroFunctionNavigation(parse, body, tokens[macro], tokens[macro + 2], macro + 4, macro + 6);
            result.alternativeParameters.Add((tokens[macro + 5], tokens[ordinary + 4]));
            return result;
        }

        internal static bool Compatible(HlslSource source, HlslDirective directive, CancellationToken cancellation, Action tick, Action<int> charge)
        {
            var tokens = PhysicalDirectiveIdentifiers.Tokens(source, directive, cancellation, tick, charge);
            // Exact two-formal replacement; all observed definitions, including after-use definitions, must pass.
            if (tokens.Count != 11 && tokens.Count != 13) { return false; }
            foreach (var token in tokens) { tick(); if (token.IsMissing || token.Kind == HlslTokenKind.Bad) { return false; } }
            bool Identifier(int i) => tokens[i].Kind == HlslTokenKind.Identifier;
            if (!Identifier(0) || tokens[1].Text != "(" || tokens[0].Span.End != tokens[1].Span.Start ||
                !Identifier(2) || tokens[3].Text != "," || !Identifier(4) || tokens[2].Text == tokens[4].Text || tokens[5].Text != ")" ||
                (tokens[6].Kind != HlslTokenKind.Identifier && !BuiltinReturn(tokens[6].Text)) ||
                tokens[7].Text != tokens[2].Text || tokens[8].Text != "(" || tokens[9].Text != tokens[4].Text || tokens[10].Text != ")") { return false; }
            if (tokens[6].Text == tokens[2].Text || tokens[6].Text == tokens[4].Text) { return false; }
            return tokens.Count == 11 || tokens[11].Text == ":" && Identifier(12) && tokens[12].Text != tokens[2].Text && tokens[12].Text != tokens[4].Text;
        }

        // Provenance-only extension: one explicit appended inout value parameter.
        // This does NOT certify expanded ownership or feed the binder projection.
        internal static bool CompatibleOrigin(HlslSource source, HlslDirective directive, string queried, CancellationToken cancellation, Action tick, Action<int> charge)
        {
            if (Compatible(source, directive, cancellation, tick, charge)) { return true; }
            var tokens = PhysicalDirectiveIdentifiers.Tokens(source, directive, cancellation, tick, charge);
            if (tokens.Count != 17 || tokens.Any(t => t.IsMissing || t.Kind == HlslTokenKind.Bad)) { return false; }
            bool Id(int i) => tokens[i].Kind == HlslTokenKind.Identifier;
            return Id(0) && tokens[1].Text == "(" && tokens[0].Span.End == tokens[1].Span.Start &&
                Id(2) && tokens[3].Text == "," && Id(4) && tokens[2].Text != tokens[4].Text && tokens[5].Text == ")" &&
                BuiltinReturn(tokens[6].Text) && tokens[7].Text == tokens[2].Text && tokens[8].Text == "(" && tokens[9].Text == tokens[4].Text &&
                tokens[10].Text == "," && tokens[11].Text == "inout" && BuiltinReturn(tokens[12].Text) && tokens[12].Text != "void" &&
                Id(13) && tokens[13].Text != queried && tokens[13].Text != tokens[2].Text && tokens[13].Text != tokens[4].Text &&
                tokens[14].Text == ":" && Id(15) && tokens[15].Text != tokens[2].Text && tokens[15].Text != tokens[4].Text && tokens[16].Text == ")";
        }

        private static bool BuiltinReturn(string text)
        {
            foreach (string scalar in new[] { "void", "bool", "int", "uint", "half", "float", "double" })
            {
                if (text == scalar) { return true; }
                if (!text.StartsWith(scalar, StringComparison.Ordinal)) { continue; }
                string suffix = text.Substring(scalar.Length);
                if (suffix.Length == 1 && suffix[0] >= '1' && suffix[0] <= '4' ||
                    suffix.Length == 3 && suffix[0] >= '1' && suffix[0] <= '4' && suffix[1] == 'x' && suffix[2] >= '1' && suffix[2] <= '4') { return true; }
            }
            return false;
        }

        internal IReadOnlyList<HlslToken> WrittenParameters(string queried, int offset, Action tick)
        {
            // Original-source parameter provenance, not expanded-use certification.
            // Check every ancestor lexical scope for possible same-name declarations;
            // a later declaration in that scope also vetoes this display-only fallback.
            var result = new List<HlslToken>();
            for (int i = parameterStart + 1; i < parameterEnd; i++)
            {
                tick(); var token = physical.Lex.Tokens[i];
                if (token.Kind == HlslTokenKind.Identifier && token.Text == queried &&
                    (physical.Lex.Tokens[i + 1].Text is "," or ")")) { result.Add(token); }
            }
            if (result.Count != 1) { return Array.Empty<HlslToken>(); }
            var pending = new Stack<HlslNode>(); pending.Push(body);
            while (pending.Count != 0)
            {
                tick(); var node = pending.Pop();
                if (node.Kind is HlslNodeKind.Block or HlslNodeKind.ForStatement && !node.Span.Contains(offset)) { continue; }
                if (node.Kind == HlslNodeKind.Function) { return Array.Empty<HlslToken>(); }
                if (node.Kind == HlslNodeKind.Declaration && node.Elements.Skip(1).OfType<HlslToken>().FirstOrDefault()?.Text == queried ||
                    node.Kind == HlslNodeKind.Declarator && node.Elements.OfType<HlslToken>().FirstOrDefault()?.Text == queried) { return Array.Empty<HlslToken>(); }
                foreach (var child in node.Elements.OfType<HlslNode>()) { pending.Push(child); }
            }
            foreach (var pair in alternativeParameters) { tick(); if (pair.From.Text == queried) { result.Add(pair.To); } }
            return result;
        }
        internal string WrittenParameterType(HlslToken parameter, Action tick)
        {
            for (int i = 1; i < physical.Lex.Tokens.Count; i++)
            { tick(); if (ReferenceEquals(physical.Lex.Tokens[i], parameter)) { return physical.Lex.Tokens[i - 1].Text; } }
            return "?";
        }
        internal bool HasWrittenLocalName(string queried, int offset, Action tick)
        {
            bool Same(string value)
            {
                tick(); if (value.Length != queried.Length) { return false; }
                for (int i = 0; i < value.Length; i++) { tick(); if (value[i] != queried[i]) { return false; } }
                return true;
            }
            for (int i = parameterStart; i < parameterEnd; i++)
            { tick(); if (physical.Lex.Tokens[i].Kind == HlslTokenKind.Identifier && Same(physical.Lex.Tokens[i].Text)) { return true; } }
            var pending = new Stack<HlslNode>(); pending.Push(body);
            while (pending.Count != 0)
            {
                tick(); var node = pending.Pop();
                // Match the physical binder's lexical owners. A completed sibling block
                // or for scope cannot shadow this query; declarations elsewhere in an
                // ancestor scope (including later/conditional ones) remain conservative.
                if ((node.Kind == HlslNodeKind.Block || node.Kind == HlslNodeKind.ForStatement) && !node.Span.Contains(offset)) { continue; }
                if (node.Kind == HlslNodeKind.Declarator && node.Elements.FirstOrDefault() is HlslToken name && Same(name.Text)) { return true; }
                if (node.Kind == HlslNodeKind.Declaration && node.Elements.Count > 1 && node.Elements[0] is HlslNode type && type.Kind == HlslNodeKind.Type &&
                    node.Elements[1] is HlslToken firstName && firstName.Kind == HlslTokenKind.Identifier && Same(firstName.Text)) { return true; }
                foreach (var element in node.Elements) { tick(); if (element is HlslNode child) { pending.Push(child); } }
            }
            return false;
        }
        private int Barrier(Action tick)
        {
            foreach (var element in body.Elements)
            {
                tick(); if (element is not HlslNode statement) { continue; }
                var pending = new Stack<ShaderLab.Syntax.SyntaxNode>(); pending.Push(statement);
                while (pending.Count != 0)
                {
                    tick(); var current = pending.Pop();
                    if (current is HlslToken token && (token.IsMissing || token.Kind == HlslTokenKind.Bad) || current is HlslNode unknown && unknown.Kind == HlslNodeKind.Unknown) { return statement.Span.Start; }
                    if (current is HlslNode node) foreach (var child in node.Elements) { tick(); pending.Push(child); }
                }
                foreach (var diagnostic in physical.Diagnostics)
                { tick(); if (diagnostic.Span.Start >= statement.Span.Start && diagnostic.Span.Start <= statement.Span.End) { return statement.Span.Start; } }
            }
            return body.Span.End;
        }
        internal bool NeedsStatementEffects(int offset, Action tick)
        {
            if (offset >= Barrier(tick)) { return true; }
            var tokens = physical.Lex.Tokens;
            for (int i = 1; i < tokens.Count; i++)
            {
                tick(); if (!tokens[i].Span.Contains(offset)) { continue; }
                if (tokens[i].Kind != HlslTokenKind.Identifier) { return false; }
                int left = i - 1;
                while (left >= 0 && tokens[left].Text != "(" && tokens[left].Text != ";" && tokens[left].Text != "{" && tokens[left].Text != "}") { tick(); left--; }
                return left >= 2 && tokens[left].Text == "(" && tokens[left - 1].Kind == HlslTokenKind.Identifier &&
                    (tokens[left - 2].Text == ";" || tokens[left - 2].Text == "{" || tokens[left - 2].Text == "}" || tokens[left - 2].Kind == HlslTokenKind.Directive);
            }
            return false;
        }
        internal DefinitionStatus? Bind(DocumentAnalysis host, int offset, CancellationToken cancellation, int maximumWork, Action tick, Action<ShaderLab.Text.TextSpan> opaque, PhysicalDeclarationNavigation? declaration = null,
            ObservedStatementEffects? effects = null, Action<int>? charge = null, Action<ShaderLab.Text.TextSpan, int, ShaderLab.Text.TextSpan>? evidence = null, Action<ShaderLab.Text.TextSpan>? unmodeled = null)
        {
            var navigationBody = body;
            HlslToken? argument = null;
            ShaderLab.Text.TextSpan argumentInvocation = default;
            if (effects != null)
            {
                int barrier = Barrier(tick);
                var omitted = new List<ShaderLab.Text.TextSpan>();
                var tokens = physical.Lex.Tokens;
                for (int i = 0; i < tokens.Count && tokens[i].Span.Start < body.Span.End; i++)
                {
                    tick(); if (tokens[i].Span.Start > offset) { break; }
                    if (tokens[i].Span.Start <= body.Span.Start) { continue; }
                    // Only actual block/statement boundaries qualify; never consume a
                    // call embedded in a declaration, condition or expression.
                    if (tokens[i - 1].Text != ";" && tokens[i - 1].Text != "{" && tokens[i - 1].Text != "}" && tokens[i - 1].Kind != HlslTokenKind.Directive && (omitted.Count == 0 || omitted[^1].End != tokens[i - 1].Span.End)) { continue; }
                    if (tokens[i].Kind != HlslTokenKind.Identifier || !effects.HasHead(tokens[i].Text)) { continue; }
                    bool queriedInvocation = false;
                    for (int a = i + 1; a < tokens.Count && tokens[a].Span.Start <= offset; a++)
                    {
                        tick(); if (tokens[a].Text == ";" || tokens[a].Text == "{" || tokens[a].Text == "}" || tokens[a].Text == ")") { break; }
                        if (tokens[a].Span.Contains(offset)) { queriedInvocation = true; break; }
                    }
                    if (tokens[i].Span.Start < barrier && !queriedInvocation) { unmodeled?.Invoke(tokens[i].Span); continue; }
                    var arguments = queriedInvocation ? new List<ObservedStatementEffects.Argument>() : null;
                    if (!effects.TryInvocation(physical, i, tokens.Count, cancellation, charge!, out var site, out var definitions, arguments)) { opaque(tokens[i].Span); return null; }
                    if (arguments != null)
                    {
                        foreach (var actual in arguments)
                        { tick(); if (actual.Token.Span.Contains(offset)) { argument = actual.Token; argumentInvocation = site; } }
                        if (argument == null) { return null; }
                    }
                    omitted.Add(site);
                    foreach (var definition in definitions) { evidence?.Invoke(site, definition.Source, definition.Definition); }
                    while (i + 1 < tokens.Count && tokens[i + 1].Span.Start < site.End) { tick(); i++; }
                }
                if (omitted.Count == 0) { opaque(body.Span); return null; }
                navigationBody = HlslParser.ParseNavigationBody(physical, body, omitted, tick, cancellation, body.Elements.OfType<HlslNode>().Any(n => n.Kind == HlslNodeKind.Directive) ? offset : null)!;
                if (navigationBody == null) { opaque(body.Span); return null; }
                // An observed macro hidden in an unrecognized statement position (for
                // example an unbraced control body) must not survive as an ordinary call.
                var remaining = new Stack<HlslNode>(); remaining.Push(navigationBody);
                while (remaining.Count != 0)
                {
                    tick(); var node = remaining.Pop();
                    if (node.Kind == HlslNodeKind.CallExpression && node.Span.Start >= barrier && node.Span.Start <= offset &&
                        node.Elements.FirstOrDefault() is HlslNode callee && callee.Kind == HlslNodeKind.NameExpression &&
                        callee.Elements.FirstOrDefault() is HlslToken identifier && effects.HasHead(identifier.Text)) { opaque(node.Span); return null; }
                    foreach (var element in node.Elements) { tick(); if (element is HlslNode child) { remaining.Push(child); } }
                }
            }
            int prefixEnd = body.Span.End;
            // Bind only a complete top-level prefix covering the query. Later statement
            // macros cannot change earlier lexical declarations; do not analyze their
            // effects or spend the query budget binding the entire generated body.
            int openGroups = 0;
            foreach (var element in effects == null || declaration != null || !navigationBody.Elements.OfType<HlslNode>().Any(n => n.Kind == HlslNodeKind.Directive) ? Array.Empty<ShaderLab.Syntax.SyntaxNode>() : navigationBody.Elements)
            {
                tick();
                if (element is HlslNode directive && directive.Kind == HlslNodeKind.Directive)
                {
                    var written = physical.Lex.Directives.FirstOrDefault(d => d.Token.Span.Equals(directive.Span));
                    if (written?.Name is "if" or "ifdef" or "ifndef") { openGroups++; }
                    else if (written?.Name == "endif") { openGroups--; }
                }
                if (element is HlslNode && element.Span.End > offset && openGroups == 0) { prefixEnd = element.Span.End; break; }
            }
            // Scan the actual envelope, never recovered/missing syntax tokens, for real closure.
            var delimiters = new Stack<string>();
            foreach (var token in physical.Lex.Tokens)
            {
                tick(); if (token.Span.Start < body.Span.Start || token.Span.Start >= body.Span.End) { continue; }
                if (token.Text == "(" || token.Text == "[" || token.Text == "{") { delimiters.Push(token.Text); }
                else if (token.Text == ")" || token.Text == "]" || token.Text == "}")
                {
                    string expected = token.Text == ")" ? "(" : token.Text == "]" ? "[" : "{";
                    if (delimiters.Count == 0 || delimiters.Pop() != expected) { return null; }
                }
            }
            if (delimiters.Count != 0 || body.Elements.LastOrDefault() is not HlslToken closing || closing.IsMissing || closing.Text != "}") { return null; }
            // Expected-token recovery in an ordinary tail must not be hidden by slicing.
            foreach (var diagnostic in physical.Diagnostics)
            {
                tick();
                if (diagnostic.Code == HlslDiagnosticCode.ExpectedToken && diagnostic.Span.Start > offset && diagnostic.Span.Start < prefixEnd &&
                    physical.Lex.Tokens.Any(t => t.Span.Start == diagnostic.Span.Start && t.Text == "}")) { opaque(diagnostic.Span); return null; }
            }
            // Prefix slicing must never hide a malformed ordinary control statement.
            var malformed = new Stack<HlslNode>(); malformed.Push(navigationBody);
            while (malformed.Count != 0)
            {
                tick(); var node = malformed.Pop();
                if (node.Span.Start >= prefixEnd) { continue; }
                if (node.Kind is HlslNodeKind.IfStatement or HlslNodeKind.ForStatement or HlslNodeKind.WhileStatement or HlslNodeKind.AttributedStatement)
                {
                    if (node.Elements.OfType<HlslToken>().Any(t => t.IsMissing) || node.Elements.LastOrDefault() is HlslNode empty && (empty.Kind == HlslNodeKind.Unknown || empty.Kind == HlslNodeKind.ExpressionStatement && empty.Elements.OfType<HlslToken>().Any(t => t.IsMissing))) { opaque(node.Span); return null; }
                }
                foreach (var child in node.Elements.OfType<HlslNode>()) { malformed.Push(child); }
            }
            var pending = new Stack<HlslNode>(); pending.Push(body);
            while (pending.Count != 0)
            {
                tick(); var node = pending.Pop();
                if (node.Kind == HlslNodeKind.Function) { opaque(node.Span); return null; }
                // Every conditional group must stay inside its original lexical block, even in the opaque suffix.
                var groups = new Stack<bool>();
                foreach (var element in node.Elements)
                {
                    tick();
                    if (element is HlslNode child) { pending.Push(child); }
                    if (element is HlslNode directive && directive.Kind == HlslNodeKind.Directive)
                    {
                        if (node.Kind != HlslNodeKind.Block) { opaque(node.Span); return null; }
                        var written = physical.Lex.Directives.FirstOrDefault(d => { tick(); return d.Token.Span.Equals(directive.Span); });
                        if (written == null) { return null; }
                        if (written.Name == "if" || written.Name == "ifdef" || written.Name == "ifndef") { groups.Push(false); }
                        else if (written.Name == "endif") { if (groups.Count == 0) { return null; } groups.Pop(); }
                        else if (written.Name == "else" || written.Name == "elif") { if (groups.Count == 0 || groups.Peek()) { return null; } groups.Pop(); groups.Push(written.Name == "else"); }
                    }
                }
                if (groups.Count != 0) { return null; }
            }
            foreach (var element in navigationBody.Elements)
            {
                tick(); if (element is not HlslNode statement) { continue; }
                bool invalid = false; var elements = new Stack<ShaderLab.Syntax.SyntaxNode>(); elements.Push(statement);
                while (elements.Count != 0)
                {
                    tick(); var current = elements.Pop();
                    if (current is HlslToken t && (t.IsMissing || t.Kind == HlslTokenKind.Bad)) { invalid = true; }
                    if (current is HlslNode n)
                    {
                        if (n.Kind == HlslNodeKind.Unknown) { invalid = true; }
                        foreach (var child in n.Elements) { tick(); elements.Push(child); }
                    }
                }
                if (effects == null) foreach (var diagnostic in physical.Diagnostics)
                { tick(); if (diagnostic.Span.Start >= statement.Span.Start && diagnostic.Span.Start <= statement.Span.End) { invalid = true; } }
                if (invalid) { prefixEnd = Math.Min(prefixEnd, statement.Span.Start); opaque(statement.Span); break; }
            }
            if (offset >= prefixEnd) { opaque(new ShaderLab.Text.TextSpan(prefixEnd, 0)); return null; }
            // Conditional prefixes cannot be cut through an unfinished group.
            int prefixGroups = 0;
            foreach (var directive in physical.Lex.Directives)
            {
                tick(); if (directive.Token.Span.Start < body.Span.Start || directive.Token.Span.Start >= prefixEnd) { continue; }
                if (directive.Name == "if" || directive.Name == "ifdef" || directive.Name == "ifndef") { prefixGroups++; }
                else if (directive.Name == "endif") { prefixGroups--; }
            }
            if (prefixGroups != 0) { opaque(new ShaderLab.Text.TextSpan(prefixEnd, 0)); return null; }
            var structure = HlslParser.ParseNavigationStructure(physical, name, parameterStart, parameterEnd, navigationBody, prefixEnd, tick, cancellation, effects != null);
            if (structure == null) { opaque(name.Span); return null; }
            var parameterNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var parameter in structure.Root.Elements.OfType<HlslNode>().Single().Elements.OfType<HlslNode>())
            {
                tick(); if (parameter.Kind != HlslNodeKind.Parameter) { continue; }
                var declared = parameter.Elements.OfType<HlslToken>().FirstOrDefault();
                if (declared == null || !parameterNames.Add(declared.Text)) { return null; }
            }
            // Bound each projected node before binding; no failed strict prefix or malformed suffix is bound.
            var preflight = new Stack<ShaderLab.Syntax.SyntaxNode>(); preflight.Push(structure.Root);
            while (preflight.Count != 0)
            {
                tick(); var element = preflight.Pop();
                if (element is HlslNode node) { foreach (var child in node.Elements) { tick(); preflight.Push(child); } }
            }
            var semantics = HlslBinder.Bind(structure, cancellation, tick);
            var argumentBinding = argument == null ? null : HlslBinder.LookupNavigationArgument(semantics, argument, argumentInvocation, cancellation, tick);
            if (argument != null && argumentBinding == null) { return null; }
            var result = OwnedFunctionDefinition.QueryCore(host, offset, cancellation, maximumWork, true, semantics,
                declaration == null ? null : (bound, use) => declaration.Validate(bound, use, tick), declaration == null ? null : tick,
                argument, argumentBinding);
            if (result != null)
            {
                foreach (var pair in alternativeParameters)
                {
                    tick();
                    var original = Protocol.LspRange.From(host.Source, pair.From.Span);
                    if (!result.Locations.Any(l => l.Range.Start.Line == original.Start.Line && l.Range.Start.Character == original.Start.Character)) { continue; }
                    var range = Protocol.LspRange.From(host.Source, pair.To.Span);
                    result.Locations.Add(new Protocol.Location { Uri = host.Document.Uri, Range = range });
                    result.Candidates.Add(new DefinitionCandidate { Kind = "Parameter", Location = new Protocol.Location { Uri = host.Document.Uri, Range = range }, Header = range,
                        Signature = physical.Lex.Source.Document.GetText(new ShaderLab.Text.TextSpan(tokensStart(pair.To), pair.To.Span.End - tokensStart(pair.To))),
                        BranchPath = pair.To.BranchPath.ToList(), Owner = "alternative written function header" });
                }
                result.CandidateCount = result.Locations.Count;
            }
            return result;

            int tokensStart(HlslToken parameter) => physical.Lex.Tokens.Last(t => t.Span.Start < parameter.Span.Start).Span.Start;
        }
    }
}
