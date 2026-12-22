using System;
using System.Collections.Generic;
using ShaderLab.Text;

namespace ShaderLab.Syntax.Hlsl
{
    public enum HlslNodeKind
    {
        CompilationUnit, Directive, Unknown, Struct, ConstantBuffer, Declaration, Declarator,
        Type, Attribute, AttributedStatement, Annotation, Parameter, Function, Block, EmptyStatement, ExpressionStatement,
        ReturnStatement, JumpStatement, IfStatement, ForStatement, WhileStatement, DoStatement,
        SwitchStatement, CaseLabel, NameExpression, LiteralExpression, UnaryExpression,
        BinaryExpression, AssignmentExpression, ConditionalExpression, CallExpression,
        MemberExpression, IndexExpression, ParenthesizedExpression, CastExpression, InitializerExpression
    }
    public sealed class HlslNode : SyntaxNode
    {
        internal HlslNode(HlslNodeKind kind, List<SyntaxNode> elements, int offset)
            : base(Range(elements, offset, false), Range(elements, offset, true))
        { Kind = kind; Elements = new List<SyntaxNode>(elements).AsReadOnly(); }
        public HlslNodeKind Kind { get; }
        public IReadOnlyList<SyntaxNode> Elements { get; }
        private static TextSpan Range(List<SyntaxNode> elements, int offset, bool full)
        {
            if (elements.Count == 0) { return new TextSpan(offset, 0); }
            int start = int.MaxValue;
            int end = 0;
            foreach (SyntaxNode element in elements)
            {
                TextSpan span = full ? element.FullSpan : element.Span;
                start = Math.Min(start, span.Start); end = Math.Max(end, span.End);
            }
            return new TextSpan(start, end - start);
        }
    }
    public sealed class HlslParseResult
    {
        internal HlslParseResult(HlslLexResult lex, HlslNode root, List<HlslDiagnostic> diagnostics)
        { Lex = lex; Root = root; Diagnostics = diagnostics.AsReadOnly(); }
        public HlslLexResult Lex { get; }
        public HlslNode Root { get; }
        public IReadOnlyList<HlslDiagnostic> Diagnostics { get; }
    }
}
