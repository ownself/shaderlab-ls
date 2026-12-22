using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using ShaderLab.Text;

namespace ShaderLab.Syntax
{
    public abstract class SyntaxNode
    {
        protected SyntaxNode(TextSpan span, TextSpan fullSpan)
        {
            if (fullSpan.Start > span.Start || fullSpan.End < span.End)
            {
                throw new ArgumentException("FullSpan must contain Span.");
            }
            Span = span;
            FullSpan = fullSpan;
        }
        public TextSpan Span { get; }
        public TextSpan FullSpan { get; }
    }

    public sealed class SyntaxTrivia
    {
        internal SyntaxTrivia(TriviaKind kind, TextSpan span, string text)
        {
            Kind = kind;
            Span = span;
            Text = text;
        }
        public TriviaKind Kind { get; }
        public TextSpan Span { get; }
        public string Text { get; }
    }

    public sealed class SyntaxToken : SyntaxNode
    {
        internal SyntaxToken(SyntaxKind kind, TextSpan span, string text, IList<SyntaxTrivia> leadingTrivia, bool missing = false)
            : base(span, new TextSpan(leadingTrivia.Count == 0 ? span.Start : leadingTrivia[0].Span.Start,
                span.End - (leadingTrivia.Count == 0 ? span.Start : leadingTrivia[0].Span.Start)))
        {
            Kind = kind;
            Text = text;
            LeadingTrivia = new ReadOnlyCollection<SyntaxTrivia>(new List<SyntaxTrivia>(leadingTrivia));
            IsMissing = missing;
        }
        public SyntaxKind Kind { get; }
        public string Text { get; }
        public IReadOnlyList<SyntaxTrivia> LeadingTrivia { get; }
        public bool IsMissing { get; }

        public static SyntaxToken Missing(SyntaxKind kind, int offset)
        {
            if (kind == SyntaxKind.EndOfFileToken || kind == SyntaxKind.BadToken)
            {
                throw new ArgumentException("This token kind cannot be synthesized as missing.", nameof(kind));
            }
            return new SyntaxToken(kind, new TextSpan(offset, 0), "", Array.Empty<SyntaxTrivia>(), true);
        }
    }

    public sealed class SyntaxDiagnostic
    {
        internal SyntaxDiagnostic(DiagnosticCode code, TextSpan span, string message, DiagnosticSeverity severity = DiagnosticSeverity.Error)
        {
            Code = code;
            Span = span;
            Message = message;
            Severity = severity;
        }
        public DiagnosticCode Code { get; }
        public DiagnosticSeverity Severity { get; }
        public TextSpan Span { get; }
        public string Message { get; }
    }

    public sealed class LexResult
    {
        internal LexResult(TextSnapshot source, IList<SyntaxToken> tokens, IList<SyntaxDiagnostic> diagnostics)
        {
            Source = source;
            Tokens = new ReadOnlyCollection<SyntaxToken>(new List<SyntaxToken>(tokens));
            Diagnostics = new ReadOnlyCollection<SyntaxDiagnostic>(new List<SyntaxDiagnostic>(diagnostics));
        }
        public TextSnapshot Source { get; }
        public IReadOnlyList<SyntaxToken> Tokens { get; }
        public IReadOnlyList<SyntaxDiagnostic> Diagnostics { get; }
    }
}
