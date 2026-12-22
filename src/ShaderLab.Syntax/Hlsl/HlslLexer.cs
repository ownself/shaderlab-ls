using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using ShaderLab.Text;

namespace ShaderLab.Syntax.Hlsl
{
    /// <summary>Independent raw-source lexer. No macro expansion or variant selection.</summary>
    public sealed class HlslLexer
    {
        public const int MaximumSourceLength = 4 * 1024 * 1024;
        public const int MaximumConditionalDepth = 64;
        private static readonly HashSet<string> Keywords = new HashSet<string>(StringComparer.Ordinal)
        {
            "struct", "cbuffer", "tbuffer", "void", "bool", "int", "uint", "half", "float", "double",
            "if", "else", "for", "while", "do", "switch", "case", "default", "break", "continue", "return", "discard",
            "const", "static", "uniform", "extern", "volatile", "inline", "in", "out", "inout", "true", "false",
            "register", "packoffset", "row_major", "column_major", "groupshared", "precise", "typedef"
        };
        private static readonly string[] Operators = { ">>=", "<<=", "++", "--", "->", "&&", "||", "==", "!=", "<=", ">=", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "<<", ">>", "::", "##" };
        private readonly HlslSource source;
        private readonly string text;
        private readonly int end;
        private readonly CancellationToken cancellation;
        private readonly int maximumTokens;
        private readonly List<HlslToken> tokens = new List<HlslToken>();
        private readonly List<HlslDirective> directives = new List<HlslDirective>();
        private readonly List<HlslDiagnostic> diagnostics = new List<HlslDiagnostic>();
        private readonly List<int> branches = new List<int>();
        private readonly List<bool> seenElse = new List<bool>();
        private int nextBranch;
        private int position;
        private bool linePrefix = true;
        private bool directiveCrossedCommentLine;
        private bool navigationContinuations;
        // Only complete-token boundaries separated by punctuation/whitespace are admitted.
        // Token-joining and comment/literal continuations are deliberately unsupported.
        public static HlslLexResult? LexNavigationReplacement(HlslSource source, Action tick, CancellationToken cancellation = default, int maximumTokens = 4096)
        {
            string text = source.Document.Text;
            for (int i = source.ContentSpan.Start; i < source.ContentSpan.End; i++)
            {
                tick(); cancellation.ThrowIfCancellationRequested();
                if (text[i] == '"' || text[i] == '\'' || text[i] == '/' && i + 1 < source.ContentSpan.End && (text[i + 1] == '/' || text[i + 1] == '*')) { return null; }
                if (text[i] != '\\') { continue; }
                int next = i + 1;
                if (next < source.ContentSpan.End && text[next] == '\r') { next++; if (next >= source.ContentSpan.End || text[next] != '\n') { return null; } }
                else if (next >= source.ContentSpan.End || text[next] != '\n') { return null; }
                char before = i > source.ContentSpan.Start ? text[i - 1] : ' ';
                // This conservative set covers actual complete declarations, controls and
                // calls without accepting split identifiers, numbers or operators.
                if (!char.IsWhiteSpace(before) && ";{}()[],".IndexOf(before) < 0) { return null; }
            }
            return new HlslLexer(source, cancellation, maximumTokens) { navigationContinuations = true }.Scan();
        }

        private static readonly ConditionalWeakTable<TextSnapshot, HlslLexResult> FullDocumentLexCache = new();
        private HlslLexer(HlslSource source, CancellationToken token, int maximumTokens)
        { this.source = source; text = source.Document.Text; position = source.ContentSpan.Start; end = source.ContentSpan.End; cancellation = token; this.maximumTokens = maximumTokens; }
        public static HlslLexResult Lex(HlslSource source, CancellationToken cancellationToken = default, int maximumTokens = int.MaxValue)
        {
            ArgumentNullException.ThrowIfNull(source);
            cancellationToken.ThrowIfCancellationRequested();
            if (source.ContentSpan.Length > MaximumSourceLength) { throw new ArgumentException("HLSL source exceeds the UTF-16 input budget.", nameof(source)); }
            bool cacheable = maximumTokens == int.MaxValue && source.ContentSpan.Start == 0 && source.ContentSpan.Length == source.Document.Length;
            if (cacheable && FullDocumentLexCache.TryGetValue(source.Document, out HlslLexResult? cached))
            {
                return cached;
            }
            HlslLexResult result = new HlslLexer(source, cancellationToken, maximumTokens).Scan();
            if (cacheable) { FullDocumentLexCache.AddOrUpdate(source.Document, result); }
            return result;
        }
        public static HlslLexResult Lex(TextSnapshot source, CancellationToken cancellationToken = default)
        { return Lex(HlslSource.FromDocument(source), cancellationToken); }

        private HlslLexResult Scan()
        {
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                if (tokens.Count >= maximumTokens) { throw new HlslTokenLimitException(maximumTokens); }
                List<HlslTrivia> trivia = ReadTrivia();
                int start = position;
                HlslTokenKind kind;
                if (position == end) { kind = HlslTokenKind.EndOfFile; }
                else if (text[position] == '#' && linePrefix) { ReadDirective(); kind = HlslTokenKind.Directive; }
                else { kind = ReadToken(); }
                HlslToken token = new HlslToken(kind, Span(start), Slice(start), trivia, branches);
                tokens.Add(token);
                if (kind == HlslTokenKind.Directive) { TrackDirective(token); }
                if (kind == HlslTokenKind.EndOfFile) { break; }
                linePrefix = kind == HlslTokenKind.Directive && directiveCrossedCommentLine;
            }
            if (branches.Count > 0) { Report(HlslDiagnosticCode.MissingEndif, end, 0, "Unclosed conditional preprocessing group."); }
            return new HlslLexResult(source, tokens, directives, diagnostics);
        }
        private List<HlslTrivia> ReadTrivia()
        {
            List<HlslTrivia> result = new List<HlslTrivia>();
            while (position < end)
            {
                Check();
                int start = position;
                HlslTriviaKind kind;
                char c = text[position];
                if (navigationContinuations && c == '\\' && position + 1 < end && IsNewline(text[position + 1]))
                {
                    position++; ReadNewline(); kind = HlslTriviaKind.Whitespace;
                }
                else if (IsNewline(c))
                {
                    ReadNewline(); linePrefix = true; kind = HlslTriviaKind.Newline;
                }
                else if (char.IsWhiteSpace(c) || c == '\uFEFF' && position == source.ContentSpan.Start)
                {
                    do { position++; Check(); } while (position < end && char.IsWhiteSpace(text[position]) && !IsNewline(text[position]));
                    kind = HlslTriviaKind.Whitespace;
                }
                else if (At("//"))
                {
                    position += 2;
                    while (position < end)
                    {
                        Check();
                        if (text[position] == '\\' && position + 1 < end && IsNewline(text[position + 1])) { position++; ReadNewline(); }
                        else if (IsNewline(text[position])) { break; }
                        else { position++; }
                    }
                    kind = HlslTriviaKind.LineComment;
                }
                else if (At("/*"))
                {
                    position += 2;
                    while (position < end && !At("*/"))
                    {
                        Check();
                        if (IsNewline(text[position])) { ReadNewline(); linePrefix = true; }
                        else { position++; }
                    }
                    if (position < end) { position += 2; }
                    else { Report(HlslDiagnosticCode.UnterminatedComment, start, position - start, "Unterminated block comment."); }
                    kind = HlslTriviaKind.BlockComment;
                }
                else { break; }
                result.Add(new HlslTrivia(kind, Span(start), Slice(start)));
            }
            return result;
        }
        private HlslTokenKind ReadToken()
        {
            int start = position;
            char c = text[position++];
            if (IsIdentifierStart(c))
            {
                while (position < end && IsIdentifierPart(text[position])) { position++; Check(); }
                return Keywords.Contains(Slice(start)) ? HlslTokenKind.Keyword : HlslTokenKind.Identifier;
            }
            if (char.IsAsciiDigit(c) || c == '.' && position < end && char.IsAsciiDigit(text[position]))
            {
                ReadNumber(c);
                return HlslTokenKind.Number;
            }
            if (c == '"' || c == '\'')
            {
                bool closed = false;
                while (position < end)
                {
                    Check();
                    if (text[position] == c) { position++; closed = true; break; }
                    if (IsNewline(text[position])) { break; }
                    if (text[position++] == '\\' && position < end)
                    {
                        if (IsNewline(text[position])) { ReadNewline(); }
                        else { position++; }
                    }
                }
                if (!closed) { Report(HlslDiagnosticCode.UnterminatedLiteral, start, position - start, "Unterminated quoted literal; recovered at newline or EOF."); }
                return c == '"' ? HlslTokenKind.String : HlslTokenKind.Character;
            }
            position = start;
            foreach (string op in Operators)
            {
                if (At(op)) { position += op.Length; return HlslTokenKind.Operator; }
            }
            position++;
            if ("(){}[];,.".IndexOf(c) >= 0) { return HlslTokenKind.Punctuation; }
            if ("+-*/%<>=!~&|^?:#".IndexOf(c) >= 0) { return HlslTokenKind.Operator; }
            Report(HlslDiagnosticCode.UnexpectedCharacter, start, 1, "Unexpected HLSL character preserved.");
            return HlslTokenKind.Bad;
        }
        private void ReadNumber(char first)
        {
            bool hex = first == '0' && position < end && (text[position] == 'x' || text[position] == 'X');
            if (hex)
            {
                position++;
                while (position < end && char.IsAsciiHexDigit(text[position])) { position++; Check(); }
            }
            else
            {
                while (position < end && char.IsAsciiDigit(text[position])) { position++; Check(); }
                if (first != '.' && position < end && text[position] == '.')
                {
                    position++;
                    while (position < end && char.IsAsciiDigit(text[position])) { position++; Check(); }
                }
                if (position < end && (text[position] == 'e' || text[position] == 'E'))
                {
                    position++;
                    if (position < end && (text[position] == '+' || text[position] == '-')) { position++; }
                    while (position < end && char.IsAsciiDigit(text[position])) { position++; Check(); }
                }
            }
            while (position < end && "uUlLfFhH".IndexOf(text[position]) >= 0) { position++; Check(); }
        }
        private void ReadDirective()
        {
            directiveCrossedCommentLine = false;
            position++;
            char quote = '\0';
            bool lineComment = false;
            while (position < end)
            {
                Check();
                if (text[position] == '\\' && position + 1 < end && IsNewline(text[position + 1])) { position++; ReadNewline(); continue; }
                if (IsNewline(text[position])) { break; }
                if (lineComment) { position++; continue; }
                if (quote != '\0')
                {
                    char value = text[position++];
                    if (value == '\\' && position < end && !IsNewline(text[position])) { position++; }
                    else if (value == quote) { quote = '\0'; }
                    continue;
                }
                if (text[position] == '"' || text[position] == '\'') { quote = text[position++]; continue; }
                if (At("//")) { position += 2; lineComment = true; continue; }
                if (At("/*"))
                {
                    int start = position;
                    position += 2;
                    while (position < end && !At("*/"))
                    {
                        Check();
                        if (IsNewline(text[position])) { ReadNewline(); directiveCrossedCommentLine = true; }
                        else { position++; }
                    }
                    if (position < end) { position += 2; }
                    else { Report(HlslDiagnosticCode.UnterminatedComment, start, position - start, "Unterminated directive block comment."); }
                    // The directive ended at the first physical newline inside the comment.
                    // Keep the entire comment opaque, then resume the new source line.
                    if (directiveCrossedCommentLine) { break; }
                    continue;
                }
                position++;
            }
        }
        private void TrackDirective(HlslToken token)
        {
            int cursor = token.Span.Start + 1;
            while (cursor < token.Span.End && (text[cursor] == ' ' || text[cursor] == '\t')) { cursor++; }
            int nameStart = cursor;
            while (cursor < token.Span.End && IsIdentifierPart(text[cursor])) { cursor++; }
            string name = text.Substring(nameStart, cursor - nameStart);
            int? branchId = null;
            bool opening = name == "if" || name == "ifdef" || name == "ifndef";
            if (opening)
            {
                if (branches.Count == MaximumConditionalDepth)
                {
                    // Stop rather than discard ancestry and invent branch identities.
                    throw new HlslConditionalDepthLimitException(MaximumConditionalDepth);
                }
                branchId = ++nextBranch;
                branches.Add(branchId.Value); seenElse.Add(false);
            }
            else if (name == "else" || name == "elif")
            {
                if (branches.Count == 0 || seenElse[seenElse.Count - 1]) { InvalidNesting(token); }
                else
                {
                    branchId = ++nextBranch; branches[branches.Count - 1] = branchId.Value;
                    if (name == "else") { seenElse[seenElse.Count - 1] = true; }
                }
            }
            else if (name == "endif")
            {
                if (branches.Count == 0) { InvalidNesting(token); }
                else { branches.RemoveAt(branches.Count - 1); seenElse.RemoveAt(seenElse.Count - 1); }
            }
            directives.Add(new HlslDirective(token, name, new TextSpan(cursor, token.Span.End - cursor), branchId));
        }
        private void InvalidNesting(HlslToken token) { Report(HlslDiagnosticCode.InvalidDirectiveNesting, token.Span.Start, token.Span.Length, "Unmatched or misplaced conditional directive."); }
        private void Check() { cancellation.ThrowIfCancellationRequested(); }
        private bool At(string value) { return position + value.Length <= end && text.AsSpan(position, value.Length).SequenceEqual(value.AsSpan()); }
        private void ReadNewline() { if (text[position++] == '\r' && position < end && text[position] == '\n') { position++; } }
        private static bool IsNewline(char c) { return c == '\r' || c == '\n'; }
        private static bool IsIdentifierStart(char c) { return c == '_' || char.IsLetter(c); }
        private static bool IsIdentifierPart(char c) { return IsIdentifierStart(c) || char.IsDigit(c); }
        private TextSpan Span(int start) { return new TextSpan(start, position - start); }
        private string Slice(int start) { return text.Substring(start, position - start); }
        private void Report(HlslDiagnosticCode code, int start, int length, string message) { diagnostics.Add(new HlslDiagnostic(code, new TextSpan(start, length), message)); }
    }
}
