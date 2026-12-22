using System;
using System.Collections.Generic;
using ShaderLab.Text;

namespace ShaderLab.Syntax.Hlsl
{
    public enum HlslTokenKind { EndOfFile, Identifier, Keyword, Number, String, Character, Operator, Punctuation, Directive, Bad }
    public enum HlslTriviaKind { Whitespace, Newline, LineComment, BlockComment }
    public enum HlslDiagnosticCode { UnexpectedCharacter, UnterminatedComment, UnterminatedLiteral, InvalidDirectiveNesting, MissingEndif, ExpectedToken, UnsupportedSyntax, NestingLimit }

    /// <summary>All ranges are document-absolute UTF-16, including embedded input.</summary>
    public sealed class HlslSource
    {
        public HlslSource(TextSnapshot document, TextSpan contentSpan)
        {
            ArgumentNullException.ThrowIfNull(document);
            if (contentSpan.End > document.Length) { throw new ArgumentOutOfRangeException(nameof(contentSpan)); }
            Document = document;
            ContentSpan = contentSpan;
        }
        public TextSnapshot Document { get; }
        public TextSpan ContentSpan { get; }
        public int ToDocumentOffset(int relativeOffset)
        {
            if (relativeOffset < 0 || relativeOffset > ContentSpan.Length) { throw new ArgumentOutOfRangeException(nameof(relativeOffset)); }
            return ContentSpan.Start + relativeOffset;
        }
        public int ToRelativeOffset(int documentOffset)
        {
            if (documentOffset < ContentSpan.Start || documentOffset > ContentSpan.End) { throw new ArgumentOutOfRangeException(nameof(documentOffset)); }
            return documentOffset - ContentSpan.Start;
        }
        public static HlslSource FromDocument(TextSnapshot document) { return new HlslSource(document, new TextSpan(0, document.Length)); }
        public static HlslSource FromEmbedded(TextSnapshot document, EmbeddedProgramNode node) { return new HlslSource(document, node.ContentSpan); }
    }
    public sealed class HlslTrivia
    {
        internal HlslTrivia(HlslTriviaKind kind, TextSpan span, string text) { Kind = kind; Span = span; Text = text; }
        public HlslTriviaKind Kind { get; }
        public TextSpan Span { get; }
        public string Text { get; }
    }
    public sealed class HlslToken : SyntaxNode
    {
        internal HlslToken(HlslTokenKind kind, TextSpan span, string text, List<HlslTrivia> trivia, List<int> branches)
            : base(span, new TextSpan(trivia.Count == 0 ? span.Start : trivia[0].Span.Start, span.End - (trivia.Count == 0 ? span.Start : trivia[0].Span.Start)))
        {
            Kind = kind; Text = text;
            LeadingTrivia = trivia.AsReadOnly();
            BranchPath = new List<int>(branches).AsReadOnly();
        }
        public HlslTokenKind Kind { get; }
        public bool IsMissing { get; private set; }
        public static HlslToken Missing(string spelling, int offset)
        {
            return new HlslToken(HlslTokenKind.Punctuation, new TextSpan(offset, 0), spelling, new List<HlslTrivia>(), new List<int>()) { IsMissing = true };
        }
        public string Text { get; }
        public IReadOnlyList<HlslTrivia> LeadingTrivia { get; }
        // IDs identify syntactic alternatives only, never evaluated conditions.
        public IReadOnlyList<int> BranchPath { get; }
    }
    public sealed class HlslDirective
    {
        internal HlslDirective(HlslToken token, string name, TextSpan arguments, int? branchId)
        { Token = token; Name = name; ArgumentsSpan = arguments; BranchId = branchId; }
        public HlslToken Token { get; }
        public string Name { get; }
        public TextSpan ArgumentsSpan { get; }
        public int? BranchId { get; }
    }
    public sealed class HlslDiagnostic
    {
        internal HlslDiagnostic(HlslDiagnosticCode code, TextSpan span, string message) { Code = code; Span = span; Message = message; }
        public HlslDiagnosticCode Code { get; }
        public TextSpan Span { get; }
        public string Message { get; }
    }
    public sealed class HlslLexResult
    {
        internal HlslLexResult(HlslSource source, List<HlslToken> tokens, List<HlslDirective> directives, List<HlslDiagnostic> diagnostics)
        { Source = source; Tokens = tokens.AsReadOnly(); Directives = directives.AsReadOnly(); Diagnostics = diagnostics.AsReadOnly(); }
        public HlslSource Source { get; }
        public IReadOnlyList<HlslToken> Tokens { get; }
        public IReadOnlyList<HlslDirective> Directives { get; }
        public IReadOnlyList<HlslDiagnostic> Diagnostics { get; }
    }
}
