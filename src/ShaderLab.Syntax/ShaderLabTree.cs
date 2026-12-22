using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using ShaderLab.Text;

namespace ShaderLab.Syntax
{
    public enum ShaderLabNodeKind
    {
        Document, Shader, Properties, SubShader, Pass, Tags, Stencil, GrabPass, PackageRequirements,
        Property, Attribute, PropertyType, PropertyDefault, Command, Tag,
        PropertyReference, HlslProgram, HlslInclude, CgProgram, CgInclude, GlslProgram, GlslInclude, Unknown
    }

    /// <summary>
    /// Structural node. Elements retain source order, including punctuation, missing tokens
    /// and unsupported syntax. Tokens occur once in the document tree.
    /// </summary>
    public class ShaderLabNode : SyntaxNode
    {
        internal ShaderLabNode(ShaderLabNodeKind kind, IList<SyntaxNode> elements, int fallbackOffset)
            : base(SpanOf(elements, fallbackOffset, false), SpanOf(elements, fallbackOffset, true))
        {
            Kind = kind;
            Elements = new ReadOnlyCollection<SyntaxNode>(new List<SyntaxNode>(elements));
        }
        public ShaderLabNodeKind Kind { get; }
        public IReadOnlyList<SyntaxNode> Elements { get; }

        private static TextSpan SpanOf(IList<SyntaxNode> elements, int offset, bool full)
        {
            if (elements.Count == 0) { return new TextSpan(offset, 0); }
            int start = int.MaxValue;
            int end = 0;
            foreach (SyntaxNode element in elements)
            {
                TextSpan span = full ? element.FullSpan : element.Span;
                start = Math.Min(start, span.Start);
                end = Math.Max(end, span.End);
            }
            return new TextSpan(start, end - start);
        }
    }

    public sealed class EmbeddedProgramNode : ShaderLabNode
    {
        internal EmbeddedProgramNode(ShaderLabNodeKind kind, SyntaxToken start, SyntaxToken body, SyntaxToken end, string expectedEnd)
            : base(kind, new SyntaxNode[] { start, body, end }, start.Span.Start)
        {
            StartToken = start;
            BodyToken = body;
            EndToken = end;
            ExpectedEnd = expectedEnd;
        }
        public SyntaxToken StartToken { get; }
        public SyntaxToken BodyToken { get; }
        public SyntaxToken EndToken { get; }
        public string ExpectedEnd { get; }
        public TextSpan ContentSpan { get { return BodyToken.Span; } }
        public bool IsTerminated { get { return !EndToken.IsMissing; } }
        public bool HasMatchingEnd { get { return IsTerminated && EndToken.Text.Equals(ExpectedEnd, StringComparison.OrdinalIgnoreCase); } }
    }

    public sealed class ShaderLabParseResult
    {
        internal ShaderLabParseResult(LexResult lex, ShaderLabNode root, IList<SyntaxDiagnostic> diagnostics)
        {
            Lex = lex;
            Root = root;
            Diagnostics = new ReadOnlyCollection<SyntaxDiagnostic>(new List<SyntaxDiagnostic>(diagnostics));
        }
        public LexResult Lex { get; }
        public ShaderLabNode Root { get; }
        public IReadOnlyList<SyntaxDiagnostic> Diagnostics { get; }
    }
}
