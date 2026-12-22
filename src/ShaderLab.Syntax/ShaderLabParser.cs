using System;
using System.Collections.Generic;
using System.Threading;
using ShaderLab.Text;

namespace ShaderLab.Syntax
{
    public sealed class ShaderLabParser
    {
        public const int MaximumSourceLength = 4 * 1024 * 1024;
        private static readonly Dictionary<string, ShaderLabNodeKind> Blocks = new Dictionary<string, ShaderLabNodeKind>(StringComparer.OrdinalIgnoreCase)
        {
            { "Shader", ShaderLabNodeKind.Shader }, { "Properties", ShaderLabNodeKind.Properties },
            { "SubShader", ShaderLabNodeKind.SubShader }, { "Pass", ShaderLabNodeKind.Pass },
            { "Tags", ShaderLabNodeKind.Tags }, { "Stencil", ShaderLabNodeKind.Stencil }, { "GrabPass", ShaderLabNodeKind.GrabPass },
            { "PackageRequirements", ShaderLabNodeKind.PackageRequirements }
        };
        private static readonly Dictionary<string, int> Commands = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            { "Lighting", 1 }, { "AlphaTest", 1 }, { "ZClip", 1 }, { "Dependency", 3 },
            { "Name", 1 }, { "LOD", 1 }, { "UsePass", 1 }, { "Fallback", 1 }, { "CustomEditor", 1 },
            { "CustomEditorForRenderPipeline", 2 },
            { "Cull", 1 }, { "ZWrite", 1 }, { "ZTest", 1 }, { "ColorMask", 1 }, { "AlphaToMask", 1 },
            { "Blend", 1 }, { "BlendOp", 1 }, { "Offset", 2 }, { "Ref", 1 }, { "ReadMask", 1 },
            { "WriteMask", 1 }, { "Comp", 1 }, { "Fail", 1 }, { "ZFail", 1 }, { "CompFront", 1 },
            { "CompBack", 1 }, { "PassFront", 1 }, { "PassBack", 1 }, { "FailFront", 1 },
            { "FailBack", 1 }, { "ZFailFront", 1 }, { "ZFailBack", 1 }
        };
        private readonly LexResult lex;
        private readonly List<SyntaxDiagnostic> diagnostics;
        private readonly CancellationToken cancellationToken;
        private int position;
        private SyntaxToken Current { get { return lex.Tokens[position]; } }

        private ShaderLabParser(LexResult lex, CancellationToken cancellationToken)
        {
            this.lex = lex;
            diagnostics = new List<SyntaxDiagnostic>(lex.Diagnostics);
            this.cancellationToken = cancellationToken;
        }

        public static ShaderLabParseResult Parse(TextSnapshot source, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(source);
            if (source.Length > MaximumSourceLength)
            {
                throw new ArgumentException("Source exceeds the parser's UTF-16 size budget.", nameof(source));
            }
            LexResult lex = ShaderLabLexer.Lex(source, cancellationToken);
            ShaderLabParser parser = new ShaderLabParser(lex, cancellationToken);
            List<SyntaxNode> elements = parser.ReadMembers(ShaderLabNodeKind.Document, 0);
            elements.Add(parser.Take());
            return new ShaderLabParseResult(lex, new ShaderLabNode(ShaderLabNodeKind.Document, elements, 0), parser.diagnostics);
        }

        private List<SyntaxNode> ReadMembers(ShaderLabNodeKind parent, int depth)
        {
            List<SyntaxNode> elements = new List<SyntaxNode>();
            while (Current.Kind != SyntaxKind.EndOfFileToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Current.Kind == SyntaxKind.CloseBraceToken && parent != ShaderLabNodeKind.Document) { break; }
                if (IsAncestorBoundary(parent)) { break; }
                int before = position;
                if (depth >= 64)
                {
                    Report(DiagnosticCode.NestingLimit, "Maximum syntax nesting reached.");
                    elements.Add(Unknown());
                }
                else if (parent == ShaderLabNodeKind.Properties)
                {
                    elements.Add(ReadProperty());
                }
                else if ((parent == ShaderLabNodeKind.Tags || parent == ShaderLabNodeKind.PackageRequirements) && Current.Kind == SyntaxKind.StringToken)
                {
                    List<SyntaxNode> tag = new List<SyntaxNode> { Take(), Expect(SyntaxKind.EqualsToken), Expect(SyntaxKind.StringToken) };
                    elements.Add(Node(ShaderLabNodeKind.Tag, tag));
                }
                else if (Current.Kind == SyntaxKind.KeywordToken && EmbeddedMarkers.TryGetEnd(Current.Text, out string expectedEnd))
                {
                    elements.Add(ReadEmbedded(expectedEnd));
                }
                else if (Blocks.TryGetValue(Current.Text, out ShaderLabNodeKind kind) &&
                    !(parent == ShaderLabNodeKind.Stencil && kind == ShaderLabNodeKind.Pass))
                {
                    if (!AllowedBlock(parent, kind))
                    {
                        Report(DiagnosticCode.UnexpectedSyntax, "Block is not valid in this context.");
                    }
                    elements.Add(ReadBlock(kind, depth + 1));
                }
                else if (Commands.TryGetValue(Current.Text, out int minimum) || parent == ShaderLabNodeKind.Stencil && Is("Pass"))
                {
                    elements.Add(ReadCommand(Math.Max(minimum, 1)));
                }
                else if (parent == ShaderLabNodeKind.GrabPass && Current.Kind == SyntaxKind.StringToken)
                {
                    elements.Add(Take());
                }
                else { elements.Add(Unknown()); }
                // A malformed property can consist entirely of missing tokens.
                if (position == before) { elements.Add(Unknown()); }
            }
            return elements;
        }

        private EmbeddedProgramNode ReadEmbedded(string expectedEnd)
        {
            SyntaxToken start = Take();
            SyntaxToken body = Take(); // Lexer always emits exactly one opaque body token.
            SyntaxToken end = Current.Kind == SyntaxKind.KeywordToken && EmbeddedMarkers.IsEnd(Current.Text)
                ? Take() : SyntaxToken.Missing(SyntaxKind.KeywordToken, Current.Span.Start);
            ShaderLabNodeKind kind = start.Text.Equals("HLSLPROGRAM", StringComparison.OrdinalIgnoreCase) ? ShaderLabNodeKind.HlslProgram :
                start.Text.Equals("HLSLINCLUDE", StringComparison.OrdinalIgnoreCase) ? ShaderLabNodeKind.HlslInclude :
                start.Text.Equals("CGPROGRAM", StringComparison.OrdinalIgnoreCase) ? ShaderLabNodeKind.CgProgram :
                start.Text.Equals("CGINCLUDE", StringComparison.OrdinalIgnoreCase) ? ShaderLabNodeKind.CgInclude :
                start.Text.Equals("GLSLPROGRAM", StringComparison.OrdinalIgnoreCase) ? ShaderLabNodeKind.GlslProgram : ShaderLabNodeKind.GlslInclude;
            return new EmbeddedProgramNode(kind, start, body, end, expectedEnd);
        }

        private ShaderLabNode ReadBlock(ShaderLabNodeKind kind, int depth)
        {
            List<SyntaxNode> elements = new List<SyntaxNode> { Take() };
            if (kind == ShaderLabNodeKind.Shader) { elements.Add(Expect(SyntaxKind.StringToken)); }
            SyntaxToken open = Expect(SyntaxKind.OpenBraceToken);
            elements.Add(open);
            elements.AddRange(ReadMembers(kind, depth));
            elements.Add(Expect(SyntaxKind.CloseBraceToken));
            return Node(kind, elements);
        }

        private ShaderLabNode ReadProperty()
        {
            List<SyntaxNode> elements = new List<SyntaxNode>();
            while (Current.Kind == SyntaxKind.OpenBracketToken)
            {
                elements.Add(ReadDelimited(ShaderLabNodeKind.Attribute, SyntaxKind.OpenBracketToken, SyntaxKind.CloseBracketToken));
            }
            if (!IsWord(Current))
            {
                if (elements.Count == 0) { return Unknown(); }
                elements.Add(Expect(SyntaxKind.IdentifierToken));
                return Node(ShaderLabNodeKind.Property, elements);
            }
            elements.Add(Take());
            elements.Add(Expect(SyntaxKind.OpenParenToken));
            elements.Add(Expect(SyntaxKind.StringToken));
            elements.Add(Expect(SyntaxKind.CommaToken));
            List<SyntaxNode> type = new List<SyntaxNode>();
            if (IsWord(Current)) { type.Add(Take()); }
            else { type.Add(Expect(SyntaxKind.IdentifierToken)); }
            if (Current.Kind == SyntaxKind.OpenParenToken)
            {
                type.Add(ReadDelimited(ShaderLabNodeKind.PropertyType, SyntaxKind.OpenParenToken, SyntaxKind.CloseParenToken));
            }
            elements.Add(Node(ShaderLabNodeKind.PropertyType, type));
            elements.Add(Expect(SyntaxKind.CloseParenToken));
            elements.Add(Expect(SyntaxKind.EqualsToken));
            List<SyntaxNode> value = new List<SyntaxNode>();
            if (Current.Kind == SyntaxKind.OpenParenToken)
            {
                value.Add(ReadDelimited(ShaderLabNodeKind.PropertyDefault, SyntaxKind.OpenParenToken, SyntaxKind.CloseParenToken));
            }
            else if (Current.Kind == SyntaxKind.StringToken || Current.Kind == SyntaxKind.NumberToken || Current.Kind == SyntaxKind.MinusToken || Current.Kind == SyntaxKind.PlusToken)
            {
                if (Current.Kind == SyntaxKind.MinusToken || Current.Kind == SyntaxKind.PlusToken) { value.Add(Take()); value.Add(Expect(SyntaxKind.NumberToken)); }
                else { value.Add(Take()); }
            }
            else { value.Add(Expect(SyntaxKind.NumberToken)); }
            if (Current.Kind == SyntaxKind.OpenBraceToken)
            {
                value.Add(ReadDelimited(ShaderLabNodeKind.PropertyDefault, SyntaxKind.OpenBraceToken, SyntaxKind.CloseBraceToken));
            }
            elements.Add(Node(ShaderLabNodeKind.PropertyDefault, value));
            return Node(ShaderLabNodeKind.Property, elements);
        }

        private ShaderLabNode ReadDelimited(ShaderLabNodeKind kind, SyntaxKind open, SyntaxKind close)
        {
            List<SyntaxNode> elements = new List<SyntaxNode> { Expect(open) };
            int balance = 1;
            int parenDepth = 0;
            while (Current.Kind != SyntaxKind.EndOfFileToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Current.Kind == close)
                {
                    balance--;
                    elements.Add(Take());
                    if (balance == 0) { return Node(kind, elements); }
                    continue;
                }
                bool nextProperty = HasNewline(Current) && IsWord(Current) && position + 1 < lex.Tokens.Count &&
                    lex.Tokens[position + 1].Kind == SyntaxKind.OpenParenToken;
                bool structuralBreak = IsStructural(Current) &&
                    !(kind == ShaderLabNodeKind.Attribute && parenDepth > 0 && !HasNewline(Current));
                if (Current.Kind == SyntaxKind.CloseBraceToken || structuralBreak || nextProperty ||
                    Current.Kind == SyntaxKind.CloseBracketToken && close != SyntaxKind.CloseBracketToken && balance == 1)
                { break; }
                if (Current.Kind == open) { balance++; }
                if (open == SyntaxKind.OpenBracketToken)
                {
                    if (Current.Kind == SyntaxKind.OpenParenToken) { parenDepth++; }
                    else if (Current.Kind == SyntaxKind.CloseParenToken && parenDepth > 0) { parenDepth--; }
                }
                elements.Add(Take());
            }
            elements.Add(Expect(close));
            return Node(kind, elements);
        }

        private ShaderLabNode ReadCommand(int minimum)
        {
            string name = Current.Text;
            List<SyntaxNode> elements = new List<SyntaxNode> { Take() };
            int arguments = 0;
            while (Current.Kind != SyntaxKind.EndOfFileToken && Current.Kind != SyntaxKind.CloseBraceToken && !HasNewline(Current))
            {
                if (IsStructural(Current) || EmbeddedMarkers.TryGetEnd(Current.Text, out _) ||
                    IsWord(Current) && Commands.ContainsKey(Current.Text)) { break; }
                if (Current.Kind == SyntaxKind.OpenBracketToken)
                {
                    elements.Add(ReadDelimited(ShaderLabNodeKind.PropertyReference, SyntaxKind.OpenBracketToken, SyntaxKind.CloseBracketToken));
                }
                else if (Current.Kind == SyntaxKind.OpenBraceToken) { break; }
                else { elements.Add(Take()); }
                arguments++;
            }
            if (arguments < minimum)
            {
                Report(DiagnosticCode.ExpectedToken, "Command arguments are missing: " + name + ".");
                elements.Add(SyntaxToken.Missing(SyntaxKind.IdentifierToken, Current.Span.Start));
            }
            return Node(ShaderLabNodeKind.Command, elements);
        }

        private static bool AllowedBlock(ShaderLabNodeKind parent, ShaderLabNodeKind child)
        {
            if (parent == ShaderLabNodeKind.Document) { return child == ShaderLabNodeKind.Shader; }
            if (parent == ShaderLabNodeKind.Shader) { return child == ShaderLabNodeKind.Properties || child == ShaderLabNodeKind.SubShader; }
            if (parent == ShaderLabNodeKind.SubShader)
            {
                return child == ShaderLabNodeKind.Pass || child == ShaderLabNodeKind.Tags || child == ShaderLabNodeKind.Stencil || child == ShaderLabNodeKind.GrabPass || child == ShaderLabNodeKind.PackageRequirements;
            }
            if (parent == ShaderLabNodeKind.GrabPass && child == ShaderLabNodeKind.Tags) { return true; }
            return parent == ShaderLabNodeKind.Pass && (child == ShaderLabNodeKind.Tags || child == ShaderLabNodeKind.Stencil || child == ShaderLabNodeKind.PackageRequirements);
        }

        private bool IsAncestorBoundary(ShaderLabNodeKind parent)
        {
            if (parent == ShaderLabNodeKind.Document) { return false; }
            if (Is("Shader")) { return true; }
            if (parent == ShaderLabNodeKind.Shader) { return false; }
            if (Is("SubShader") || Is("Properties") || Is("Fallback") || Is("CustomEditor") || Is("CustomEditorForRenderPipeline")) { return true; }
            return (parent == ShaderLabNodeKind.Pass || parent == ShaderLabNodeKind.Tags || parent == ShaderLabNodeKind.PackageRequirements || parent == ShaderLabNodeKind.Stencil || parent == ShaderLabNodeKind.GrabPass)
                && (Is("Pass") && parent != ShaderLabNodeKind.Stencil || Is("GrabPass") || Is("UsePass"));
        }

        private ShaderLabNode Unknown()
        {
            Report(DiagnosticCode.UnsupportedSyntax, "Unsupported or misplaced ShaderLab syntax preserved.");
            List<SyntaxNode> elements = new List<SyntaxNode> { Take() };
            // Unknown legacy blocks must not donate their closing brace to a parent Pass.
            if (((SyntaxToken)elements[0]).Kind == SyntaxKind.OpenBraceToken)
            {
                int balance = 1;
                while (Current.Kind != SyntaxKind.EndOfFileToken && balance > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    SyntaxToken token = Take();
                    elements.Add(token);
                    if (token.Kind == SyntaxKind.OpenBraceToken) { balance++; }
                    if (token.Kind == SyntaxKind.CloseBraceToken) { balance--; }
                }
                if (balance > 0) { elements.Add(Expect(SyntaxKind.CloseBraceToken)); }
            }
            return Node(ShaderLabNodeKind.Unknown, elements);
        }
        private SyntaxToken Expect(SyntaxKind kind)
        {
            if (Current.Kind == kind) { return Take(); }
            Report(DiagnosticCode.ExpectedToken, "Expected " + kind + ".");
            return SyntaxToken.Missing(kind, Current.Span.Start);
        }
        private SyntaxToken Take()
        {
            SyntaxToken token = Current;
            if (position < lex.Tokens.Count - 1) { position++; }
            return token;
        }
        private ShaderLabNode Node(ShaderLabNodeKind kind, List<SyntaxNode> elements)
        {
            return new ShaderLabNode(kind, elements, Current.Span.Start);
        }
        private bool Is(string text) { return Current.Text.Equals(text, StringComparison.OrdinalIgnoreCase); }
        private static bool IsWord(SyntaxToken token) { return token.Kind == SyntaxKind.IdentifierToken || token.Kind == SyntaxKind.KeywordToken; }
        private static bool IsStructural(SyntaxToken token) { return IsWord(token) && Blocks.ContainsKey(token.Text); }
        private static bool HasNewline(SyntaxToken token)
        {
            foreach (SyntaxTrivia trivia in token.LeadingTrivia)
            {
                if (trivia.Text.IndexOfAny(new[] { '\r', '\n' }) >= 0) { return true; }
            }
            return false;
        }
        private void Report(DiagnosticCode code, string message)
        {
            diagnostics.Add(new SyntaxDiagnostic(code, Current.Span, message,
                code == DiagnosticCode.UnsupportedSyntax ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error));
        }
    }
}
