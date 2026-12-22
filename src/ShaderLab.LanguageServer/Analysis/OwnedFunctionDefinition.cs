using System;
using System.Collections.Generic;
using System.Threading;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Semantics;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.LanguageServer.Analysis
{
    // Physical lexical evidence only: never a certificate of macro-expanded binding.
    public static class OwnedFunctionDefinition
    {
        public static DefinitionStatus? Query(DocumentAnalysis host, int offset, CancellationToken cancellation = default)
            => QueryCore(host, offset, cancellation, 100000);

        public static DefinitionStatus? QueryPotential(DocumentAnalysis host, int offset, CancellationToken cancellation = default)
            => QueryCore(host, offset, cancellation, 100000, true);

        internal static DefinitionStatus? QueryCore(DocumentAnalysis host, int offset, CancellationToken cancellation, int maximumWork, bool potential = false, HlslSemanticResult? navigationStructure = null, Action<HlslSemanticResult, HlslToken>? validatedUse = null, Action? navigationWork = null, HlslToken? navigationArgument = null, HlslBinding? navigationArgumentBinding = null)
        {
            var budget = new WorkBudget(maximumWork, "Owned function navigation work budget exceeded.", cancellation, parentTick: navigationWork);
            void Tick() => budget.Tick();
            bool Statement(HlslNode node)
            {
                Tick();
                switch (node.Kind)
                {
                    case HlslNodeKind.Block: case HlslNodeKind.EmptyStatement: case HlslNodeKind.ExpressionStatement:
                    case HlslNodeKind.Declaration: case HlslNodeKind.ReturnStatement: case HlslNodeKind.JumpStatement:
                    case HlslNodeKind.IfStatement: case HlslNodeKind.WhileStatement: case HlslNodeKind.ForStatement:
                    case HlslNodeKind.DoStatement: case HlslNodeKind.SwitchStatement: case HlslNodeKind.AttributedStatement:
                        return true;
                    default: return false;
                }
            }
            bool CompleteAttributedStatement(HlslNode node)
            {
                int attributes = 0;
                foreach (var element in node.Elements)
                {
                    Tick();
                    if (element is not HlslNode child) { return false; }
                    if (child.Kind == HlslNodeKind.Attribute) { attributes++; continue; }
                    // Nested attributed statements are checked independently by the whole-unit traversal.
                    return attributes > 0 && attributes == node.Elements.Count - 1 && Statement(child);
                }
                return false;
            }
            bool CompleteControl(HlslNode node)
            {
                int index = 0;
                bool Token(string text)
                {
                    Tick();
                    return index < node.Elements.Count && node.Elements[index++] is HlslToken token && !token.IsMissing && token.Text == text;
                }
                bool Child(bool statement)
                {
                    Tick();
                    if (index >= node.Elements.Count || node.Elements[index++] is not HlslNode child) { return false; }
                    if (!statement) { return child.Kind != HlslNodeKind.EmptyStatement && child.Elements.Count != 0; }
                    return Statement(child);
                }
                if (node.Kind == HlslNodeKind.DoStatement)
                {
                    return Token("do") && Child(true) && Token("while") && Token("(") && Child(false) && Token(")") && Token(";") && index == node.Elements.Count;
                }
                string keyword = node.Kind == HlslNodeKind.IfStatement ? "if" : node.Kind == HlslNodeKind.ForStatement ? "for" : node.Kind == HlslNodeKind.SwitchStatement ? "switch" : "while";
                if (!Token(keyword) || !Token("(")) { return false; }
                if (node.Kind == HlslNodeKind.ForStatement)
                {
                    // Each for clause is optional, but both separators and the body are required.
                    for (int clause = 0; clause < 3; clause++)
                    {
                        Tick();
                        if (index < node.Elements.Count && node.Elements[index] is HlslNode && !Child(false)) { return false; }
                        if (!Token(clause == 2 ? ")" : ";")) { return false; }
                    }
                }
                else if (!Child(false) || !Token(")")) { return false; }
                if (!Child(true)) { return false; }
                if (node.Kind == HlslNodeKind.IfStatement && index < node.Elements.Count)
                { if (!Token("else") || !Child(true)) { return false; } }
                return index == node.Elements.Count;
            }
            // Deliberately lazy: only multi-declarator self queries pay for this finite
            // original-node grammar proof; ordinary use navigation keeps its existing cost.
            bool CompleteMultipleDeclaration(HlslNode declaration, HlslToken queriedName, HlslNode function)
            {
                bool WrittenToken(SyntaxNode element, string text)
                { Tick(); return element is HlslToken token && !token.IsMissing && token.Text == text; }
                bool ExpressionKind(SyntaxNode element)
                {
                    Tick();
                    return element is HlslNode n && n.Kind >= HlslNodeKind.NameExpression && n.Kind <= HlslNodeKind.InitializerExpression;
                }
                bool ExpressionShape(HlslNode node)
                {
                    Tick(); var e = node.Elements; int count = e.Count;
                    bool E(int i) => i < count && ExpressionKind(e[i]);
                    bool T(int i, string text) => i < count && WrittenToken(e[i], text);
                    switch (node.Kind)
                    {
                        case HlslNodeKind.NameExpression:
                        case HlslNodeKind.LiteralExpression:
                            return count == 1 && e[0] is HlslToken;
                        case HlslNodeKind.ParenthesizedExpression:
                            return count == 3 && T(0, "(") && E(1) && T(2, ")");
                        case HlslNodeKind.CastExpression:
                            return count == 4 && T(0, "(") && e[1] is HlslNode type && type.Kind == HlslNodeKind.Type && T(2, ")") && E(3);
                        case HlslNodeKind.BinaryExpression:
                        case HlslNodeKind.AssignmentExpression:
                            return count == 3 && E(0) && e[1] is HlslToken && E(2);
                        case HlslNodeKind.UnaryExpression:
                            return count == 2 && (E(0) && e[1] is HlslToken || e[0] is HlslToken && E(1));
                        case HlslNodeKind.ConditionalExpression:
                            return count == 5 && E(0) && T(1, "?") && E(2) && T(3, ":") && E(4);
                        case HlslNodeKind.MemberExpression:
                            return count == 3 && E(0) && T(1, ".") && e[2] is HlslToken name && name.Kind == HlslTokenKind.Identifier;
                        case HlslNodeKind.IndexExpression:
                            return count == 4 && E(0) && T(1, "[") && E(2) && T(3, "]");
                        case HlslNodeKind.CallExpression:
                        case HlslNodeKind.InitializerExpression:
                            int start = node.Kind == HlslNodeKind.CallExpression ? 2 : 1;
                            if (start == 2 && (!E(0) || !T(1, "(")) || start == 1 && !T(0, "{")) { return false; }
                            // Written zero-argument named calls are complete expressions.
                            // Empty builtin constructors and initializer lists remain outside
                            // this finite grammar; literals are not supported callees.
                            if (start == 2 && e[0] is HlslNode callee && callee.Kind == HlslNodeKind.LiteralExpression) { return false; }
                            if (start == 2 && count == 3 && T(2, ")"))
                            {
                                Tick();
                                if (e[0] is not HlslNode named || named.Kind != HlslNodeKind.NameExpression || named.Elements.Count != 1 ||
                                    named.Elements[0] is not HlslToken identifier || identifier.Kind != HlslTokenKind.Identifier) { return false; }
                                // The physical lexer also classifies vector type spellings
                                // as identifiers; do not mistake them for named functions.
                                foreach (string scalar in new[] { "void", "bool", "int", "uint", "half", "float", "double" })
                                {
                                    Tick();
                                    for (int i = 0; i < identifier.Text.Length; i++) { Tick(); }
                                    if (identifier.Text == scalar) { return false; }
                                    if (!identifier.Text.StartsWith(scalar, StringComparison.Ordinal)) { continue; }
                                    string suffix = identifier.Text.Substring(scalar.Length);
                                    if (suffix.Length == 1 && suffix[0] >= '1' && suffix[0] <= '4' ||
                                        suffix.Length == 3 && suffix[0] >= '1' && suffix[0] <= '4' && suffix[1] == 'x' && suffix[2] >= '1' && suffix[2] <= '4') { return false; }
                                }
                                return true;
                            }
                            if (count < start + 2 || !T(count - 1, start == 2 ? ")" : "}")) { return false; }
                            for (int i = start; i < count - 1; i++)
                            { Tick(); if ((i - start) % 2 == 0 ? !E(i) : !T(i, ",")) { return false; } }
                            return (count - start) % 2 == 0;
                        default: return true;
                    }
                }
                bool found = false;
                bool Slot(HlslNode owner, ref int index)
                {
                    Tick();
                    if (index >= owner.Elements.Count || owner.Elements[index++] is not HlslToken name || name.IsMissing || name.Kind != HlslTokenKind.Identifier) { return false; }
                    if (name.Span.Equals(queriedName.Span)) { found = true; }
                    if (index >= owner.Elements.Count || !WrittenToken(owner.Elements[index++], "=")) { return false; }
                    return index < owner.Elements.Count && ExpressionKind(owner.Elements[index++]);
                }
                int index = 0;
                Tick();
                if (declaration.Elements.Count == 0 || declaration.Elements[index++] is not HlslNode type || type.Kind != HlslNodeKind.Type || !Slot(declaration, ref index)) { return false; }
                int later = 0;
                while (index < declaration.Elements.Count - 1)
                {
                    Tick();
                    if (!WrittenToken(declaration.Elements[index++], ",") || index >= declaration.Elements.Count ||
                        declaration.Elements[index++] is not HlslNode declarator || declarator.Kind != HlslNodeKind.Declarator) { return false; }
                    int slot = 0;
                    if (!Slot(declarator, ref slot) || slot != declarator.Elements.Count) { return false; }
                    later++;
                }
                if (!found || later == 0 || index != declaration.Elements.Count - 1 || !WrittenToken(declaration.Elements[index], ";")) { return false; }
                // Check every expression in the original unit, not just the queried slot.
                // The main traversal already rejects recovery, nested functions and branch cuts.
                var expressions = new Stack<HlslNode>(); expressions.Push(function);
                while (expressions.Count != 0)
                {
                    Tick(); var node = expressions.Pop();
                    if (!ExpressionShape(node)) { return false; }
                    foreach (var child in node.Elements) { Tick(); if (child is HlslNode n) { expressions.Push(n); } }
                }
                return true;
            }
            HlslParseResult? hostDirectiveParse = null;
            var blockDirectiveTokens = new HashSet<HlslToken>(ReferenceEqualityComparer.Instance);
            bool ConditionalBlock(HlslNode block)
            {
                var groups = new Stack<bool>();
                foreach (var element in block.Elements)
                {
                    Tick();
                    if (element is not HlslNode directive || directive.Kind != HlslNodeKind.Directive) { continue; }
                    Tick();
                    if (directive.Elements.Count != 1 || directive.Elements[0] is not HlslToken directiveToken ||
                        directiveToken.Kind != HlslTokenKind.Directive || directiveToken.IsMissing) { return false; }
                    string? name = null;
                    foreach (var written in hostDirectiveParse!.Lex.Directives)
                    { Tick(); if (ReferenceEquals(written.Token, directiveToken)) { name = written.Name; break; } }
                    if (name == "if" || name == "ifdef" || name == "ifndef") { groups.Push(false); }
                    else if (name == "else" || name == "elif")
                    {
                        if (groups.Count == 0 || groups.Peek()) { return false; }
                        groups.Pop(); groups.Push(name == "else");
                    }
                    else if (name == "endif") { if (groups.Count == 0) { return false; } groups.Pop(); }
                    else { return false; }
                    Tick(); blockDirectiveTokens.Add(directiveToken);
                }
                return groups.Count == 0;
            }
            try
            {
                Tick();
                HlslSemanticResult? semantics = navigationStructure ?? host.HlslSemantics;
                foreach (var embedded in navigationStructure == null ? host.EmbeddedHlsl : Array.Empty<EmbeddedHlslAnalysis>())
                {
                    Tick();
                    if (embedded.Parse != null && embedded.Parse.Lex.Source.ContentSpan.Contains(offset)) { semantics = embedded.Semantics; break; }
                }
                if (semantics == null) { return null; }
                var parse = semantics.Parse; hostDirectiveParse = parse;
                HlslNode? function = null;
                foreach (var element in parse.Root.Elements)
                {
                    Tick();
                    if (element is HlslNode node && node.Kind == HlslNodeKind.Function && node.Span.Contains(offset)) { function = node; break; }
                }
                if (function == null) { return null; }
                HlslNode? body = null;
                foreach (var element in function.Elements) { Tick(); if (element is HlslNode node && node.Kind == HlslNodeKind.Block) { body = node; } }
                if (body == null) { return null; }
                if (potential && navigationStructure == null)
                {
                    // Header ownership is unconditional; conditional structure is confined to blocks.
                    foreach (var token in parse.Lex.Tokens)
                    { Tick(); if (token.Span.Start >= function.Span.Start && token.Span.Start < body.Span.Start && token.BranchPath.Count != 0) { return null; } }
                }
                foreach (var diagnostic in parse.Diagnostics)
                { Tick(); if (diagnostic.Span.Start >= function.Span.Start && diagnostic.Span.Start <= function.Span.End) { return null; } }
                // Validate the entire owned unit, not a recovered prefix near the use.
                // Directives and conditional headers/bodies are deliberately unsupported.
                var pending = new Stack<SyntaxNode>(); pending.Push(function);
                HlslToken? use = null;
                var delimiters = new Stack<string>();
                while (pending.Count != 0)
                {
                    Tick(); var element = pending.Pop();
                    if (element is HlslNode node)
                    {
                        if (node.Kind == HlslNodeKind.Unknown || !potential && node.Kind == HlslNodeKind.Directive ||
                            node.Kind == HlslNodeKind.Function && !ReferenceEquals(node, function)) { return null; }
                        if (potential && node.Kind == HlslNodeKind.Block && !ConditionalBlock(node)) { return null; }
                        if (potential && node.Kind != HlslNodeKind.Block)
                        {
                            foreach (var child in node.Elements)
                            { Tick(); if (child is HlslNode directive && directive.Kind == HlslNodeKind.Directive) { return null; } }
                        }
                        // The tolerant parser can omit required control children without a diagnostic.
                        // Check their written grammar shape before trusting the completed unit.
                        if ((node.Kind == HlslNodeKind.IfStatement || node.Kind == HlslNodeKind.WhileStatement ||
                            node.Kind == HlslNodeKind.ForStatement || node.Kind == HlslNodeKind.SwitchStatement ||
                            node.Kind == HlslNodeKind.DoStatement) && !CompleteControl(node)) { return null; }
                        if (node.Kind == HlslNodeKind.AttributedStatement && !CompleteAttributedStatement(node)) { return null; }
                        if (node.Kind == HlslNodeKind.ParenthesizedExpression && node.Elements.Count == 2) { return null; }
                        if (node.Kind == HlslNodeKind.MemberExpression && node.Span.Contains(offset))
                        {
                            if (!potential) { return null; }
                            Tick();
                            if (node.Elements.Count == 0 || node.Elements[node.Elements.Count - 1].Span.Contains(offset)) { return null; }
                        }
                        for (int i = node.Elements.Count - 1; i >= 0; i--) { Tick(); pending.Push(node.Elements[i]); }
                    }
                    else if (element is HlslToken token)
                    {
                        if (token.IsMissing || token.Kind == HlslTokenKind.Bad || !potential && token.BranchPath.Count != 0) { return null; }
                        if (token.Kind == HlslTokenKind.Directive)
                        {
                            Tick();
                            // Raw tokens in types, headers or expressions are not block-local directives.
                            if (!potential || !blockDirectiveTokens.Contains(token)) { return null; }
                        }
                        if (token.Text == "(" || token.Text == "{" || token.Text == "[") { delimiters.Push(token.Text); }
                        else if (token.Text == ")" || token.Text == "}" || token.Text == "]")
                        {
                            string expected = token.Text == ")" ? "(" : token.Text == "}" ? "{" : "[";
                            if (delimiters.Count == 0 || delimiters.Pop() != expected) { return null; }
                        }
                        if (token.Kind == HlslTokenKind.Identifier && token.Span.Contains(offset)) { use = token; }
                    }
                }
                if (navigationArgument != null)
                {
                    if (navigationStructure == null || navigationArgumentBinding == null ||
                        !navigationArgument.Span.Contains(offset) || !navigationArgumentBinding.Span.Equals(navigationArgument.Span) ||
                        !body.Span.Contains(offset) || use != null) { return null; }
                    use = navigationArgument;
                }
                if (use == null || delimiters.Count != 0) { return null; }
                validatedUse?.Invoke(semantics, use);
                HlslBinding? binding = navigationArgumentBinding;
                foreach (var candidate in semantics.Bindings) { Tick(); if (candidate.Span.Equals(use.Span)) { binding = candidate; break; } }
                // Declaration identifiers are not expression bindings. Match the original
                // name span only after the same whole-function validation used for uses.
                HlslSymbol? self = null;
                if (binding == null)
                {
                    foreach (var symbol in semantics.Symbols)
                    {
                        Tick();
                        if (!symbol.Declaration.Equals(use.Span) || symbol.Kind != HlslSymbolKind.Parameter && symbol.Kind != HlslSymbolKind.Variable) { continue; }
                        if (self != null) { return null; }
                        self = symbol;
                    }
                    if (self != null)
                    {
                        HlslNode? declaration = null;
                        var declarations = new Stack<HlslNode>(); declarations.Push(function);
                        while (declarations.Count != 0)
                        {
                            Tick(); var node = declarations.Pop();
                            if ((node.Kind == HlslNodeKind.Parameter || node.Kind == HlslNodeKind.Declaration) && node.Span.Contains(use.Span.Start))
                            { if (declaration != null) { return null; } declaration = node; }
                            foreach (var child in node.Elements)
                            {
                                Tick();
                                if (child is HlslNode n && n.Span.Contains(use.Span.Start)) { declarations.Push(n); }
                            }
                        }
                        if (declaration == null) { return null; }
                        bool multiple = false;
                        foreach (var child in declaration.Elements)
                        { Tick(); if (child is HlslNode n && n.Kind == HlslNodeKind.Declarator) { multiple = true; } }
                        if (multiple)
                        {
                            if (!CompleteMultipleDeclaration(declaration, use, function)) { return null; }
                            foreach (var declared in semantics.Symbols)
                            {
                                Tick();
                                if (!declaration.Span.Contains(declared.Declaration.Start)) { continue; }
                                foreach (var other in declared.Scope.Symbols)
                                {
                                    Tick(); bool same = other.Name.Length == declared.Name.Length;
                                    for (int i = 0; same && i < declared.Name.Length; i++) { Tick(); same = other.Name[i] == declared.Name[i]; }
                                    if (!ReferenceEquals(other, declared) && same) { return null; }
                                }
                            }
                        }
                        // Duplicate written names in the same physical scope do not establish
                        // an unambiguous recognized declaration owner.
                        foreach (var other in self.Scope.Symbols)
                        {
                            Tick();
                            bool same = other.Name.Length == self.Name.Length;
                            for (int i = 0; same && i < self.Name.Length; i++) { Tick(); same = other.Name[i] == self.Name[i]; }
                            if (!ReferenceEquals(other, self) && same) { return null; }
                        }
                    }
                }
                if (self == null && !body.Span.Contains(offset)) { return null; }
                IReadOnlyList<HlslSymbol> symbols = self != null ? new[] { self } : binding?.Candidates ?? Array.Empty<HlslSymbol>();
                if (symbols.Count == 0 || symbols.Count > 128 || !potential && symbols.Count != 1) { return null; }
                var locations = new List<Location>();
                var candidates = new List<DefinitionCandidate>();
                foreach (var symbol in symbols)
                {
                    Tick();
                    if (symbol.Kind != HlslSymbolKind.Parameter && symbol.Kind != HlslSymbolKind.Variable || !function.Span.Contains(symbol.Declaration.Start)) { return null; }
                    bool owned = false;
                    for (var scope = symbol.Scope; scope != null && !ReferenceEquals(scope, semantics.RootScope); scope = scope.Parent)
                    {
                        Tick(); if (!scope.IsClosed) { return null; }
                        if (scope.Span.Equals(function.Span)) { owned = true; }
                    }
                    if (!owned) { return null; }
                    var location = new Location { Uri = host.Document.Uri, Range = LspRange.From(host.Source, symbol.Declaration) };
                    locations.Add(location);
                    candidates.Add(new DefinitionCandidate { Kind = symbol.Kind.ToString(), Location = location,
                        Header = LspRange.From(host.Source, symbol.Declaration), Signature = symbol.Name,
                        Owner = "physical ordinary function", OwnerKind = "Function" });
                }
                return new DefinitionStatus {
                    Mode = "Exploratory", Outcome = navigationArgument != null ? "PotentialMacroArgumentOrigin" : self != null ? "PhysicalDeclarationSelf" : potential ? "PotentialWrittenFunctionLocal" : "OwnedFunctionLocal", SemanticStatus = "NotRequested",
                    Interpretation = self != null ? "Original recognized parameter/local declaration name in a validated physical function scope; self-location, not an expression binding. Strict references, rename and diagnostics are unchanged." : potential ? "Potential written parameter/local declarations under physical conditional branches. Not certified or macro-expanded binding; strict references, rename and diagnostics are unchanged." : "Physical lexical parameter/local binding in a complete ordinary written function. Not macro-expanded semantic binding; strict references, rename and diagnostics are unchanged.",
                    CandidateCount = locations.Count, Locations = locations, Candidates = candidates,
                    Sources = new List<DefinitionSource> { new DefinitionSource { Id = 0, Uri = host.Document.Uri, Range = LspRange.From(host.Source, function.Span), Root = true, Functions = 1 } },
                    Counters = new DefinitionCounters { Work = budget.Count }
                };
            }
            catch (GuardedQueryBudgetException) when (navigationStructure == null && navigationWork == null) { return null; }
        }
    }
}
