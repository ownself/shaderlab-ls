using System;
using System.Collections.Generic;
using System.Threading;
using ShaderLab.Text;

namespace ShaderLab.Syntax
{
    /// <summary>Lossless ShaderLab lexer with opaque HLSL/CG bodies.</summary>
    public sealed class ShaderLabLexer
    {
        private readonly TextSnapshot source;
        private readonly string text;
        private readonly List<SyntaxDiagnostic> diagnostics = new List<SyntaxDiagnostic>();
        private int position;

        private ShaderLabLexer(TextSnapshot source)
        {
            this.source = source;
            text = source.Text;
        }

        public static LexResult Lex(TextSnapshot source, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(source);
            return new ShaderLabLexer(source).Scan(cancellationToken);
        }

        private LexResult Scan(CancellationToken cancellationToken)
        {
            List<SyntaxToken> tokens = new List<SyntaxToken>();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                List<SyntaxTrivia> trivia = ReadTrivia(cancellationToken);
                int start = position;
                SyntaxKind kind = position == text.Length ? SyntaxKind.EndOfFileToken : ReadToken();
                TextSpan span = new TextSpan(start, position - start);
                tokens.Add(new SyntaxToken(kind, span, source.GetText(span), trivia));
                if (kind == SyntaxKind.EndOfFileToken) { break; }
                string spelling = source.GetText(span);
                if (kind == SyntaxKind.KeywordToken && EmbeddedMarkers.TryGetEnd(spelling, out string expectedEnd))
                {
                    int bodyStart = position;
                    string? actualEnd = ReadEmbeddedBody(cancellationToken);
                    TextSpan bodySpan = new TextSpan(bodyStart, position - bodyStart);
                    tokens.Add(new SyntaxToken(SyntaxKind.EmbeddedCodeToken, bodySpan, source.GetText(bodySpan), Array.Empty<SyntaxTrivia>()));
                    if (actualEnd == null)
                    {
                        Report(DiagnosticCode.UnterminatedProgram, start, span.Length, "Missing " + expectedEnd + "; embedded body preserved to EOF.");
                    }
                    else if (!actualEnd.Equals(expectedEnd, StringComparison.OrdinalIgnoreCase))
                    {
                        Report(DiagnosticCode.MismatchedProgramEnd, position, actualEnd.Length, "Expected " + expectedEnd + ".");
                    }
                }
            }
            return new LexResult(source, tokens, diagnostics);
        }

        // End markers are standalone words outside comments/quoted literals. Raw source
        // (including preprocessor branches) is scanned; macros are deliberately not evaluated.
        private string? ReadEmbeddedBody(CancellationToken cancellationToken)
        {
            while (position < text.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Peek() == '/' && Peek(1) == '/')
                {
                    position += 2;
                    while (position < text.Length)
                    {
                        if (Peek() == '\\' && (Peek(1) == '\r' || Peek(1) == '\n'))
                        {
                            position += 2;
                            if (text[position - 1] == '\r' && Peek() == '\n') { position++; }
                        }
                        else if (Peek() == '\r' || Peek() == '\n') { break; }
                        else { position++; }
                    }
                }
                else if (Peek() == '/' && Peek(1) == '*')
                {
                    position += 2;
                    while (position < text.Length && !(Peek() == '*' && Peek(1) == '/'))
                    {
                        if ((position & 4095) == 0) { cancellationToken.ThrowIfCancellationRequested(); }
                        position++;
                    }
                    if (position < text.Length) { position += 2; }
                }
                else if (Peek() == '"' || Peek() == '\'')
                {
                    char quote = text[position++];
                    while (position < text.Length)
                    {
                        char current = text[position++];
                        if (current == quote) { break; }
                        if (current == '\\' && position < text.Length)
                        {
                            char escaped = text[position++];
                            if (escaped == '\r' && Peek() == '\n') { position++; }
                        }
                        else if (current == '\r' || current == '\n') { break; }
                    }
                }
                else if (char.IsLetterOrDigit(Peek()) || Peek() == '_')
                {
                    int start = position++;
                    while (position < text.Length && (char.IsLetterOrDigit(Peek()) || Peek() == '_')) { position++; }
                    string word = text.Substring(start, position - start);
                    if (EmbeddedMarkers.IsEnd(word))
                    {
                        position = start;
                        return word;
                    }
                }
                else { position++; }
            }
            return null;
        }

        private List<SyntaxTrivia> ReadTrivia(CancellationToken cancellationToken)
        {
            List<SyntaxTrivia> trivia = new List<SyntaxTrivia>();
            while (position < text.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int start = position;
                TriviaKind kind;
                char current = text[position];
                if (current == '\r' || current == '\n')
                {
                    kind = TriviaKind.EndOfLine;
                    position++;
                    if (current == '\r' && Peek() == '\n') { position++; }
                }
                else if (char.IsWhiteSpace(current) || current == '\uFEFF' && position == 0)
                {
                    kind = TriviaKind.Whitespace;
                    do { position++; } while (position < text.Length && char.IsWhiteSpace(text[position]) && text[position] != '\r' && text[position] != '\n');
                }
                else if (current == '/' && Peek(1) == '/')
                {
                    kind = TriviaKind.LineComment;
                    position += 2;
                    while (position < text.Length && Peek() != '\r' && Peek() != '\n') { position++; }
                }
                else if (current == '/' && Peek(1) == '*')
                {
                    kind = TriviaKind.BlockComment;
                    position += 2;
                    while (position < text.Length && !(Peek() == '*' && Peek(1) == '/'))
                    {
                        if ((position & 4095) == 0) { cancellationToken.ThrowIfCancellationRequested(); }
                        position++;
                    }
                    if (position < text.Length) { position += 2; }
                    else { Report(DiagnosticCode.UnterminatedComment, start, position - start, "Unterminated block comment."); }
                }
                else { break; }
                TextSpan span = new TextSpan(start, position - start);
                trivia.Add(new SyntaxTrivia(kind, span, source.GetText(span)));
            }
            return trivia;
        }

        private SyntaxKind ReadToken()
        {
            char current = Peek();
            if (char.IsLetter(current) || current == '_')
            {
                int start = position++;
                while (position < text.Length && (char.IsLetterOrDigit(Peek()) || Peek() == '_')) { position++; }
                return ShaderLabKeywords.IsKeyword(text.Substring(start, position - start)) ? SyntaxKind.KeywordToken : SyntaxKind.IdentifierToken;
            }
            // ShaderLab property type names may begin with a digit.
            if (current == '2' || current == '3')
            {
                int end = position + 1;
                while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_')) { end++; }
                string candidate = text.Substring(position, end - position);
                if (candidate.Equals("2D", StringComparison.OrdinalIgnoreCase) ||
                    candidate.Equals("3D", StringComparison.OrdinalIgnoreCase) ||
                    candidate.Equals("2DArray", StringComparison.OrdinalIgnoreCase))
                {
                    position = end;
                    return SyntaxKind.IdentifierToken;
                }
            }
            if (char.IsAsciiDigit(current) || current == '.' && char.IsAsciiDigit(Peek(1))) { return ReadNumber(); }
            if (current == '"') { return ReadString(); }
            position++;
            switch (current)
            {
                case '{': return SyntaxKind.OpenBraceToken;
                case '}': return SyntaxKind.CloseBraceToken;
                case '(': return SyntaxKind.OpenParenToken;
                case ')': return SyntaxKind.CloseParenToken;
                case '[': return SyntaxKind.OpenBracketToken;
                case ']': return SyntaxKind.CloseBracketToken;
                case ',': return SyntaxKind.CommaToken;
                case '.': return SyntaxKind.DotToken;
                case ':': return SyntaxKind.ColonToken;
                case ';': return SyntaxKind.SemicolonToken;
                case '=': return SyntaxKind.EqualsToken;
                case '+': return SyntaxKind.PlusToken;
                case '-': return SyntaxKind.MinusToken;
                case '*': return SyntaxKind.StarToken;
                case '/': return SyntaxKind.SlashToken;
                case '%': return SyntaxKind.PercentToken;
                case '<': return SyntaxKind.LessToken;
                case '>': return SyntaxKind.GreaterToken;
                case '!': return SyntaxKind.BangToken;
                case '&': return SyntaxKind.AmpersandToken;
                case '|': return SyntaxKind.PipeToken;
                case '^': return SyntaxKind.CaretToken;
                case '~': return SyntaxKind.TildeToken;
                case '?': return SyntaxKind.QuestionToken;
                case '#': return SyntaxKind.HashToken;
                default:
                    Report(DiagnosticCode.UnexpectedCharacter, position - 1, 1, "Unexpected character.");
                    return SyntaxKind.BadToken;
            }
        }

        private SyntaxKind ReadNumber()
        {
            int start = position;
            while (char.IsAsciiDigit(Peek())) { position++; }
            if (Peek() == '.')
            {
                position++;
                while (char.IsAsciiDigit(Peek())) { position++; }
            }
            if (Peek() == 'e' || Peek() == 'E')
            {
                position++;
                if (Peek() == '+' || Peek() == '-') { position++; }
                int digits = position;
                while (char.IsAsciiDigit(Peek())) { position++; }
                if (position == digits) { Report(DiagnosticCode.InvalidNumber, start, position - start, "Exponent requires digits."); }
            }
            return SyntaxKind.NumberToken;
        }

        private SyntaxKind ReadString()
        {
            int start = position++;
            while (position < text.Length && Peek() != '\r' && Peek() != '\n')
            {
                char current = text[position++];
                if (current == '"') { return SyntaxKind.StringToken; }
                if (current == '\\')
                {
                    if (position == text.Length || Peek() == '\r' || Peek() == '\n') { break; }
                    char escape = text[position++];
                    if (escape != '"' && escape != '\\' && escape != 'n' && escape != 'r' && escape != 't' && escape != '0')
                    {
                        Report(DiagnosticCode.InvalidEscape, position - 2, 2, "Unsupported string escape.");
                    }
                }
            }
            Report(DiagnosticCode.UnterminatedString, start, position - start, "Unterminated string literal.");
            return SyntaxKind.StringToken;
        }

        private char Peek(int distance = 0)
        {
            return distance < text.Length - position ? text[position + distance] : '\0';
        }

        private void Report(DiagnosticCode code, int start, int length, string message)
        {
            diagnostics.Add(new SyntaxDiagnostic(code, new TextSpan(start, length), message));
        }
    }
}
