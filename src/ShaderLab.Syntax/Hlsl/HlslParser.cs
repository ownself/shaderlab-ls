using System;
using System.Collections.Generic;
using System.Threading;

namespace ShaderLab.Syntax.Hlsl
{
    /// <summary>Bounded structural HLSL parser; unknown macro syntax remains local and lossless.</summary>
    public sealed class HlslParser
    {
        public const int MaximumDepth = 64;
        private readonly HlslLexResult lex;
        private readonly CancellationToken cancellation;
        private readonly List<HlslDiagnostic> diagnostics;
        private int position;
        private Action? navigationWork;
        private int depth;
        private IReadOnlyList<ShaderLab.Text.TextSpan>? navigationEffects;
        private HlslToken Current { get { return lex.Tokens[position]; } }
        private string Text { get { return Current.Text; } }
        private bool End { get { return Current.Kind == HlslTokenKind.EndOfFile; } }
        private HlslParser(HlslLexResult lex, CancellationToken token)
        { this.lex = lex; cancellation = token; diagnostics = new List<HlslDiagnostic>(lex.Diagnostics); }
        public static HlslParseResult Parse(HlslSource source, CancellationToken token = default)
        {
            return Parse(HlslLexer.Lex(source, token), token);
        }
        public static HlslParseResult Parse(HlslLexResult lex, CancellationToken token = default)
        {
            HlslParser parser = new HlslParser(lex, token);
            List<SyntaxNode> elements = new List<SyntaxNode>();
            while (!parser.End) { elements.Add(parser.ParseItem(false)); }
            elements.Add(parser.Take());
            return new HlslParseResult(parser.lex, parser.Node(HlslNodeKind.CompilationUnit, elements), parser.diagnostics);
        }
        public static HlslParseResult Parse(ShaderLab.Text.TextSnapshot source, CancellationToken token = default)
        { return Parse(HlslSource.FromDocument(source), token); }
        // Navigation-only common structure. No expanded header or fabricated body is parsed.
        // Every child/token retains its original absolute source provenance.
        public static HlslParseResult? ParseNavigationStructure(HlslParseResult physical, HlslToken name,
            int parameterStart, int parameterEnd, HlslNode body, int prefixEnd, Action tick, CancellationToken token = default, bool validatedEffects = false)
        {
            var parser = new HlslParser(physical.Lex, token) { position = parameterStart, navigationWork = tick };
            var prefix = new List<SyntaxNode>();
            foreach (var element in body.Elements)
            {
                tick();
                if (element is HlslToken brace && (brace.Text == "{" || brace.Text == "}") || element.Span.End <= prefixEnd) { prefix.Add(element); }
            }
            var navigationBody = new HlslNode(HlslNodeKind.Block, prefix, body.Span.Start);
            var elements = new List<SyntaxNode> { name };
            while (parser.position < parameterEnd)
            {
                var parts = new List<SyntaxNode> { parser.Type() };
                if (!parser.Word(parser.Current)) { return null; }
                parts.Add(parser.Take()); parser.Suffix(parts);
                elements.Add(parser.Node(HlslNodeKind.Parameter, parts));
                if (parser.position == parameterEnd) { break; }
                if (parser.Text != ",") { return null; }
                elements.Add(parser.Take());
                if (parser.position == parameterEnd) { return null; }
            }
            if (parser.position != parameterEnd || elements.Count == 1 || parser.diagnostics.Count != physical.Lex.Diagnostics.Count) { return null; }
            elements.Add(navigationBody);
            var function = new HlslNode(HlslNodeKind.Function, elements, name.Span.Start);
            var diagnostics = new List<HlslDiagnostic>();
            foreach (var diagnostic in physical.Diagnostics)
            {
                tick();
                if (!validatedEffects && diagnostic.Span.Start >= body.Span.Start && diagnostic.Span.Start < prefixEnd) { diagnostics.Add(diagnostic); }
            }
            return new HlslParseResult(physical.Lex,
                new HlslNode(HlslNodeKind.CompilationUnit, new List<SyntaxNode> { function }, name.Span.Start), diagnostics);
        }
        // Independent original-source statement parsing for abstract navigation effects.
        public static HlslParseResult? ParseNavigationStatements(HlslSource source, Action tick, CancellationToken token = default)
        {
            var lex = HlslLexer.LexNavigationReplacement(source, tick, token);
            if (lex == null) { return null; }
            var parser = new HlslParser(lex, token) { navigationWork = tick };
            var elements = parser.ReadSequence(true);
            if (!parser.End || parser.diagnostics.Count != 0) { return null; }
            elements.Add(parser.Take());
            return new HlslParseResult(parser.lex, parser.Node(HlslNodeKind.CompilationUnit, elements), parser.diagnostics);
        }
        public static HlslNode? ParseNavigationBody(HlslParseResult physical, HlslNode body,
            IReadOnlyList<ShaderLab.Text.TextSpan> effects, Action tick, CancellationToken token = default, int? queryOffset = null)
        {
            var parser = new HlslParser(physical.Lex, token) { navigationWork = tick, navigationEffects = effects };
            while (!parser.End && parser.Current.Span.Start < body.Span.Start) { tick(); parser.position++; }
            var parsed = parser.Block();
            if (!parsed.Span.Equals(body.Span)) { return null; }
            foreach (var diagnostic in parser.diagnostics)
            {
                tick();
                // A later opaque macro suffix must not discard an independently closed
                // prefix. The caller still validates physical closure and ordinary tails.
                if (!queryOffset.HasValue || diagnostic.Span.Start <= queryOffset.Value ||
                    diagnostic.Span.Start < body.Span.Start || diagnostic.Span.Start >= body.Span.End) { return null; }
            }
            return parsed;
        }
        // Validate one original macro replacement as an expression without inventing a
        // statement terminator or wrapper. Used only for bounded effect summaries.
        public static HlslNode? ParseNavigationExpression(HlslSource source, Action tick, CancellationToken token)
        {
            var lex = HlslLexer.LexNavigationReplacement(source, tick, token);
            if (lex == null || lex.Diagnostics.Count != 0) { return null; }
            var parser = new HlslParser(lex, token) { navigationWork = tick };
            var expression = parser.Expression();
            return parser.End && parser.diagnostics.Count == 0 ? expression : null;
        }
        private HlslToken Take() { cancellation.ThrowIfCancellationRequested(); navigationWork?.Invoke(); HlslToken token = Current;
            if (navigationWork != null) { foreach (char ignored in token.Text) { cancellation.ThrowIfCancellationRequested(); navigationWork(); } } if (!End) { position++; } return token; }
        private HlslToken Expect(string value)
        {
            if (Text == value) { return Take(); }
            Report(HlslDiagnosticCode.ExpectedToken, "Expected '" + value + "'.");
            return HlslToken.Missing(value, Current.Span.Start);
        }
        private HlslNode Node(HlslNodeKind kind, List<SyntaxNode> elements) { return new HlslNode(kind, elements, Current.Span.Start); }
        private void Report(HlslDiagnosticCode code, string message) { diagnostics.Add(new HlslDiagnostic(code, Current.Span, message)); }
        private string Peek(int distance) { return lex.Tokens[Math.Min(position + distance, lex.Tokens.Count - 1)].Text; }
        private bool Word(HlslToken token) { return token.Kind == HlslTokenKind.Identifier || token.Kind == HlslTokenKind.Keyword; }
        private List<SyntaxNode> ReadSequence(bool statements)
        {
            List<SyntaxNode> elements = new List<SyntaxNode>();
            while (!End && Text != "}")
            {
                if (navigationEffects != null)
                {
                    bool omitted = false;
                    foreach (var effect in navigationEffects)
                    {
                        navigationWork?.Invoke();
                        if (effect.Start != Current.Span.Start) { continue; }
                        while (!End && Current.Span.Start < effect.End) { Take(); }
                        omitted = true; break;
                    }
                    if (omitted) { continue; }
                }
                int before = position;
                elements.Add(ParseItem(statements));
                if (position == before) { elements.Add(Unknown()); }
            }
            return elements;
        }
        private HlslNode ParseItem(bool statement)
        {
            cancellation.ThrowIfCancellationRequested();
            if (depth >= MaximumDepth) { Report(HlslDiagnosticCode.NestingLimit, "HLSL nesting budget reached."); return Unknown(); }
            depth++;
            try
            {
                if (Current.Kind == HlslTokenKind.Directive) { return Node(HlslNodeKind.Directive, new List<SyntaxNode> { Take() }); }
                if (Text == "{") { return Block(); }
                if (Text == ";") { return Node(HlslNodeKind.EmptyStatement, new List<SyntaxNode> { Take() }); }
                if (Text == "struct" || Text == "cbuffer" || Text == "tbuffer") { return Aggregate(); }
                if (statement)
                {
                    if (Text == "[" || IsUnityStatementAttributeMacro(Current) && IsControlKeyword(Peek(1)))
                    {
                        List<SyntaxNode> parts = new List<SyntaxNode>();
                        while (Text == "[" || IsUnityStatementAttributeMacro(Current) && IsControlKeyword(Peek(1)))
                        {
                            parts.Add(Text == "[" ? Group(HlslNodeKind.Attribute, "[", "]") : Node(HlslNodeKind.Attribute, new List<SyntaxNode> { Take() }));
                        }
                        if (!End && Text != "}") { parts.Add(ParseItem(true)); }
                        return Node(HlslNodeKind.AttributedStatement, parts);
                    }
                    if (Text == "if" || Text == "while" || Text == "switch" || Text == "for") { return Control(); }
                    if (Text == "do")
                    {
                        List<SyntaxNode> parts = new List<SyntaxNode> { Take(), ParseItem(true), Expect("while"), Expect("(") };
                        if (Text != ")" && !End) { parts.Add(Expression()); }
                        parts.Add(Expect(")")); parts.Add(Expect(";"));
                        return Node(HlslNodeKind.DoStatement, parts);
                    }
                    if (Text == "return" || Text == "break" || Text == "continue" || Text == "discard")
                    {
                        bool returning = Text == "return";
                        List<SyntaxNode> parts = new List<SyntaxNode> { Take() };
                        if (returning && Text != ";" && Text != "}" && !End) { parts.Add(Expression()); }
                        parts.Add(Expect(";"));
                        return Node(returning ? HlslNodeKind.ReturnStatement : HlslNodeKind.JumpStatement, parts);
                    }
                    if (Text == "case" || Text == "default")
                    {
                        bool hasValue = Text == "case";
                        List<SyntaxNode> parts = new List<SyntaxNode> { Take() };
                        if (hasValue) { parts.Add(Expression(2)); }
                        parts.Add(Expect(":")); return Node(HlslNodeKind.CaseLabel, parts);
                    }
                }
                if (LooksLikeDeclaration()) { return Declaration(true); }
                if (!statement) { return Unknown(); }
                List<SyntaxNode> expression = new List<SyntaxNode> { Expression() };
                expression.Add(Expect(";"));
                return Node(HlslNodeKind.ExpressionStatement, expression);
            }
            finally { depth--; }
        }
        private HlslNode Block()
        {
            List<SyntaxNode> parts = new List<SyntaxNode> { Expect("{") };
            parts.AddRange(ReadSequence(true)); parts.Add(Expect("}"));
            return Node(HlslNodeKind.Block, parts);
        }
        private HlslNode Aggregate()
        {
            bool structure = Text == "struct";
            List<SyntaxNode> parts = new List<SyntaxNode> { Take() };
            if (Word(Current)) { parts.Add(Take()); }
            while (!End && Text != "{" && Text != ";" && Current.Kind != HlslTokenKind.Directive) { parts.Add(Take()); }
            if (Text == "{")
            {
                parts.Add(Take()); parts.AddRange(ReadSequence(false)); parts.Add(Expect("}"));
            }
            if (structure) { parts.Add(Expect(";")); }
            else if (Text == ";") { parts.Add(Take()); }
            return Node(structure ? HlslNodeKind.Struct : HlslNodeKind.ConstantBuffer, parts);
        }
        private bool LooksLikeDeclaration()
        {
            if (Text == "[") { return true; }
            if (!DeclarationWord(Current)) { return false; }
            if (Word(lex.Tokens[Math.Min(position + 1, lex.Tokens.Count - 1)]))
            {
                HlslToken next = lex.Tokens[Math.Min(position + 1, lex.Tokens.Count - 1)];
                if (!DeclarationWord(next)) { return false; }
                // A standalone Unity buffer terminator is an opaque recovery boundary, not
                // a return type. Do not generalize uppercase spelling to arbitrary user types.
                if (Text == "CBUFFER_END" &&
                    lex.Source.Document.GetPosition(Current.Span.Start).Line < lex.Source.Document.GetPosition(next.Span.Start).Line)
                { return false; }
                // An opaque standalone macro can precede a perfectly ordinary declaration.
                // Do not consume its return type as the macro's variable name. Keep the
                // opaque token Unknown; this is recovery, not knowledge of a macro body.
                if (!Modifier(Text) && Word(lex.Tokens[Math.Min(position + 2, lex.Tokens.Count - 1)]) &&
                    lex.Source.Document.GetPosition(Current.Span.Start).Line <
                    lex.Source.Document.GetPosition(lex.Tokens[position + 1].Span.Start).Line)
                { return false; }
                return true;
            }
            if (Peek(1) != "<") { return false; }
            int balance = 0;
            for (int index = position + 1; index < lex.Tokens.Count; index++)
            {
                cancellation.ThrowIfCancellationRequested();
                string value = lex.Tokens[index].Text;
                if (value == "<") { balance++; }
                else if (value == ">") { balance--; }
                else if (value == ">>") { balance -= 2; }
                if (balance <= 0) { return index + 1 < lex.Tokens.Count && lex.Tokens[index + 1].Kind == HlslTokenKind.Identifier; }
                if (value == ";" || value == "{" || value == "}" || lex.Tokens[index].Kind == HlslTokenKind.Directive) { break; }
            }
            return false;
        }
        private static bool IsUnityStatementAttributeMacro(HlslToken token)
        {
            return token.Kind == HlslTokenKind.Identifier && (
                token.Text == "UNITY_BRANCH" || token.Text == "UNITY_FLATTEN" ||
                token.Text == "UNITY_UNROLL" || token.Text == "UNITY_LOOP" ||
                token.Text == "UNITY_FASTOPT" || token.Text == "UNITY_FORCECASE" || token.Text == "UNITY_CALL");
        }
        private static bool IsControlKeyword(string value)
        {
            return value == "if" || value == "for" || value == "while" || value == "do" || value == "switch";
        }
        private static bool DeclarationWord(HlslToken token)
        {
            return token.Kind == HlslTokenKind.Identifier || token.Kind == HlslTokenKind.Keyword &&
                token.Text != "if" && token.Text != "else" && token.Text != "while" && token.Text != "for" &&
                token.Text != "do" && token.Text != "switch" && token.Text != "case" && token.Text != "default" &&
                token.Text != "return" && token.Text != "break" && token.Text != "continue" && token.Text != "discard" &&
                token.Text != "true" && token.Text != "false";
        }
        private static bool Modifier(string value)
        {
            return value == "static" || value == "const" || value == "uniform" || value == "extern" || value == "inline" ||
                value == "in" || value == "out" || value == "inout" || value == "row_major" || value == "column_major" ||
                value == "groupshared" || value == "precise" || value == "volatile" || value == "nointerpolation" || value == "centroid" ||
                value == "linear" || value == "noperspective" || value == "sample";
        }
        private HlslNode Type()
        {
            List<SyntaxNode> parts = new List<SyntaxNode>();
            while (Modifier(Text)) { parts.Add(Take()); }
            if (Word(Current)) { parts.Add(Take()); }
            else { parts.Add(Expect("type")); }
            if (Text == "<")
            {
                int balance = 0;
                do
                {
                    if (Text == "<") { balance++; }
                    if (Text == ">") { balance--; }
                    if (Text == ">>") { balance -= 2; }
                    parts.Add(Take());
                } while (!End && balance > 0 && Text != ";" && Text != "{" && Text != "}");
                if (balance > 0) { parts.Add(Expect(">")); }
            }
            return Node(HlslNodeKind.Type, parts);
        }
        private HlslNode Declaration(bool semicolon)
        {
            List<SyntaxNode> parts = new List<SyntaxNode>();
            while (Text == "[") { parts.Add(Group(HlslNodeKind.Attribute, "[", "]")); }
            parts.Add(Type());
            parts.Add(Current.Kind == HlslTokenKind.Identifier ? Take() : Expect("identifier"));
            if (Text == "(")
            {
                parts.Add(Take());
                while (!End && Text != ")" && Text != "{" && Text != "}" && Current.Kind != HlslTokenKind.Directive)
                {
                    int before = position;
                    List<SyntaxNode> parameter = new List<SyntaxNode> { Type() };
                    if (Current.Kind == HlslTokenKind.Identifier) { parameter.Add(Take()); }
                    Suffix(parameter);
                    if (Text == "=") { parameter.Add(Take()); parameter.Add(Expression(2)); }
                    parts.Add(Node(HlslNodeKind.Parameter, parameter));
                    if (Text != ",") { break; }
                    parts.Add(Take());
                    if (position == before) { break; }
                }
                parts.Add(Expect(")")); Annotation(parts);
                if (Text == "{") { parts.Add(ParseItem(true)); }
                else { parts.Add(Expect(";")); }
                return Node(HlslNodeKind.Function, parts);
            }
            Suffix(parts);
            if (Text == "=") { parts.Add(Take()); parts.Add(Expression(2)); }
            while (Text == ",")
            {
                parts.Add(Take());
                List<SyntaxNode> declarator = new List<SyntaxNode> { Current.Kind == HlslTokenKind.Identifier ? Take() : Expect("identifier") };
                Suffix(declarator);
                if (Text == "=") { declarator.Add(Take()); declarator.Add(Expression(2)); }
                parts.Add(Node(HlslNodeKind.Declarator, declarator));
            }
            if (semicolon) { parts.Add(Expect(";")); }
            return Node(HlslNodeKind.Declaration, parts);
        }
        private void Suffix(List<SyntaxNode> parts)
        {
            while (Text == "[") { parts.Add(Group(HlslNodeKind.Annotation, "[", "]")); }
            Annotation(parts);
        }
        private void Annotation(List<SyntaxNode> parts)
        {
            while (Text == ":")
            {
                List<SyntaxNode> annotation = new List<SyntaxNode> { Take() };
                if (Word(Current)) { annotation.Add(Take()); }
                else { annotation.Add(Expect("semantic")); }
                if (Text == "(") { annotation.Add(Group(HlslNodeKind.Annotation, "(", ")")); }
                parts.Add(Node(HlslNodeKind.Annotation, annotation));
            }
        }
        private HlslNode Group(HlslNodeKind kind, string open, string close)
        {
            List<SyntaxNode> parts = new List<SyntaxNode> { Expect(open) };
            int balance = 1;
            while (!End && Text != ";" && Text != "{" && Text != "}" && Current.Kind != HlslTokenKind.Directive)
            {
                if (Text == close)
                {
                    balance--;
                    if (balance == 0) { parts.Add(Take()); return Node(kind, parts); }
                }
                if (Text == open) { balance++; }
                parts.Add(Take());
            }
            parts.Add(Expect(close)); return Node(kind, parts);
        }
        private HlslNode Control()
        {
            string name = Text;
            List<SyntaxNode> parts = new List<SyntaxNode> { Take(), Expect("(") };
            if (name == "for")
            {
                if (Text != ";") { parts.Add(LooksLikeDeclaration() ? Declaration(false) : Expression()); }
                parts.Add(Expect(";"));
                if (Text != ";" && Text != ")" && !End) { parts.Add(Expression()); }
                parts.Add(Expect(";"));
                if (Text != ")" && !End) { parts.Add(Expression()); }
            }
            else if (Text != ")" && !End) { parts.Add(Expression()); }
            parts.Add(Expect(")"));
            if (!End && Text != "}") { parts.Add(ParseItem(true)); }
            if (name == "if" && Text == "else") { parts.Add(Take()); if (!End && Text != "}") { parts.Add(ParseItem(true)); } }
            HlslNodeKind kind = name == "if" ? HlslNodeKind.IfStatement : name == "for" ? HlslNodeKind.ForStatement : name == "switch" ? HlslNodeKind.SwitchStatement : HlslNodeKind.WhileStatement;
            return Node(kind, parts);
        }
        private HlslNode Expression(int minimum = 1)
        {
            if (depth >= MaximumDepth) { Report(HlslDiagnosticCode.NestingLimit, "Expression nesting budget reached."); return Unknown(); }
            depth++;
            try
            {
                HlslNode left;
                if (Text == "+" || Text == "-" || Text == "!" || Text == "~" || Text == "++" || Text == "--")
                { left = Node(HlslNodeKind.UnaryExpression, new List<SyntaxNode> { Take(), Expression(14) }); }
                else if (Text == "(" && (LooksLikeBuiltinCast() || LooksLikeLiteralNamedCast()))
                {
                    List<SyntaxNode> parts = new List<SyntaxNode> { Take(), Type(), Expect(")"), Expression(14) };
                    left = Node(HlslNodeKind.CastExpression, parts);
                }
                else if (Text == "(")
                {
                    List<SyntaxNode> parts = new List<SyntaxNode> { Take() };
                    if (Text != ")") { parts.Add(Expression()); }
                    parts.Add(Expect(")")); left = Node(HlslNodeKind.ParenthesizedExpression, parts);
                }
                else if (Text == "{")
                {
                    List<SyntaxNode> parts = new List<SyntaxNode> { Take() };
                    while (!End && Text != "}")
                    {
                        int before = position; parts.Add(Expression(2));
                        if (Text == ",") { parts.Add(Take()); } else { break; }
                        if (position == before) { break; }
                    }
                    parts.Add(Expect("}")); left = Node(HlslNodeKind.InitializerExpression, parts);
                }
                else if (Word(Current)) { left = Node(HlslNodeKind.NameExpression, new List<SyntaxNode> { Take() }); }
                else if (Current.Kind == HlslTokenKind.Number || Current.Kind == HlslTokenKind.String || Current.Kind == HlslTokenKind.Character)
                { left = Node(HlslNodeKind.LiteralExpression, new List<SyntaxNode> { Take() }); }
                else
                {
                    List<SyntaxNode> parts = new List<SyntaxNode>();
                    Report(HlslDiagnosticCode.ExpectedToken, "Expected expression.");
                    // Leave recovery delimiters and directives to their owning production.
                    if (!End && Text != ";" && Text != ")" && Text != "]" && Text != "}" && Text != "," && Current.Kind != HlslTokenKind.Directive) { parts.Add(Take()); }
                    return Node(HlslNodeKind.Unknown, parts);
                }
                while (!End)
                {
                    if (Text == "(" || Text == "[" || Text == "." || Text == "++" || Text == "--")
                    {
                        List<SyntaxNode> parts = new List<SyntaxNode> { left, Take() };
                        string op = ((HlslToken)parts[1]).Text;
                        if (op == "(")
                        {
                            while (!End && Text != ")" && Text != ";" && Text != "}" && Current.Kind != HlslTokenKind.Directive)
                            {
                                int before = position; parts.Add(Expression(2));
                                if (Text != ",") { break; } parts.Add(Take());
                                if (position == before) { break; }
                            }
                            parts.Add(Expect(")")); left = Node(HlslNodeKind.CallExpression, parts);
                        }
                        else if (op == "[") { if (Text != "]") { parts.Add(Expression()); } parts.Add(Expect("]")); left = Node(HlslNodeKind.IndexExpression, parts); }
                        else if (op == ".") { parts.Add(Word(Current) ? Take() : Expect("member")); left = Node(HlslNodeKind.MemberExpression, parts); }
                        else { left = Node(HlslNodeKind.UnaryExpression, parts); }
                        continue;
                    }
                    if (Text == "?" && minimum <= 3)
                    {
                        List<SyntaxNode> parts = new List<SyntaxNode> { left, Take(), Expression(), Expect(":"), Expression(3) };
                        left = Node(HlslNodeKind.ConditionalExpression, parts); continue;
                    }
                    int precedence = Precedence(Text);
                    if (precedence < minimum) { break; }
                    bool assignment = precedence == 2;
                    left = Node(assignment ? HlslNodeKind.AssignmentExpression : HlslNodeKind.BinaryExpression,
                        new List<SyntaxNode> { left, Take(), Expression(assignment ? precedence : precedence + 1) });
                }
                return left;
            }
            finally { depth--; }
        }
        private bool LooksLikeLiteralNamedCast()
        {
            if (position + 3 >= lex.Tokens.Count) { return false; }
            HlslToken open = Current, name = lex.Tokens[position + 1], close = lex.Tokens[position + 2], operand = lex.Tokens[position + 3];
            // A numeric literal cannot continue a parenthesized name expression.
            return name.Kind == HlslTokenKind.Identifier && close.Text == ")" && operand.Kind == HlslTokenKind.Number &&
                !open.IsMissing && !name.IsMissing && !close.IsMissing && !operand.IsMissing &&
                SameBranch(open, name) && SameBranch(open, close) && SameBranch(open, operand);
        }
        private static bool SameBranch(HlslToken left, HlslToken right)
        {
            if (left.BranchPath.Count != right.BranchPath.Count) { return false; }
            for (int i = 0; i < left.BranchPath.Count; i++) { if (left.BranchPath[i] != right.BranchPath[i]) { return false; } }
            return true;
        }
        private bool LooksLikeBuiltinCast()
        {
            if (Peek(2) != ")") { return false; }
            string name = Peek(1);
            foreach (string scalar in new[] { "float", "half", "double", "int", "uint", "bool" })
            {
                if (name == scalar) { return true; }
                if (!name.StartsWith(scalar, StringComparison.Ordinal)) { continue; }
                string suffix = name.Substring(scalar.Length);
                if (suffix.Length == 1 && suffix[0] >= '1' && suffix[0] <= '4') { return true; }
                if (suffix.Length == 3 && suffix[1] == 'x' && suffix[0] >= '1' && suffix[0] <= '4' && suffix[2] >= '1' && suffix[2] <= '4') { return true; }
            }
            return false;
        }
        private static int Precedence(string op)
        {
            switch (op)
            {
                case ",": return 1;
                case "=": case "+=": case "-=": case "*=": case "/=": case "%=": case "&=": case "|=": case "^=": case "<<=": case ">>=": return 2;
                case "||": return 4; case "&&": return 5; case "|": return 6; case "^": return 7; case "&": return 8;
                case "==": case "!=": return 9; case "<": case ">": case "<=": case ">=": return 10;
                case "<<": case ">>": return 11; case "+": case "-": return 12; case "*": case "/": case "%": return 13;
                default: return 0;
            }
        }
        private HlslNode Unknown()
        {
            Report(HlslDiagnosticCode.UnsupportedSyntax, "Unknown HLSL syntax preserved without semantic assumptions.");
            List<SyntaxNode> parts = new List<SyntaxNode>();
            if (End) { return Node(HlslNodeKind.Unknown, parts); }
            int balance = 0;
            do
            {
                string spelling = Text;
                if (balance == 0 && (spelling == "}" || Current.Kind == HlslTokenKind.Directive) && parts.Count > 0) { break; }
                if (spelling == "{" || spelling == "(" || spelling == "[") { balance++; }
                if (spelling == "}" || spelling == ")" || spelling == "]") { balance--; }
                parts.Add(Take());
                if (spelling == ";" || balance <= 0) { break; }
            } while (!End);
            return Node(HlslNodeKind.Unknown, parts);
        }
    }
}
