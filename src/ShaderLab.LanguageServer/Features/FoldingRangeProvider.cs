using System;
using System.Collections.Generic;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.LanguageServer.Features
{
    public static class FoldingRangeProvider
    {
        private const int MaximumRanges = 4096;

        public static List<FoldingRange> Build(DocumentAnalysis analysis, CancellationToken cancellation = default)
        {
            ArgumentNullException.ThrowIfNull(analysis);
            cancellation.ThrowIfCancellationRequested();
            var results = new List<FoldingRange>();
            var seen = new HashSet<(int Start, int End)>();
            TextSnapshot source = analysis.Source;

            void Add(int startLine, int endLine, string? kind = null)
            {
                if (results.Count >= MaximumRanges || endLine <= startLine) { return; }
                if (seen.Add((startLine, endLine)))
                {
                    results.Add(new FoldingRange { StartLine = startLine, EndLine = endLine, Kind = kind });
                }
            }

            void AddSpan(TextSpan span, string? kind = null)
            {
                if (span.Length <= 0 || results.Count >= MaximumRanges) { return; }
                int startLine = source.GetPosition(span.Start).Line;
                int endLine = source.GetPosition(Math.Max(span.Start, span.End - 1)).Line;
                Add(startLine, endLine, kind);
            }

            if (analysis.Parse != null)
            {
                CollectShaderLab(analysis.Parse.Root, AddSpan, cancellation);
                foreach (var embedded in analysis.EmbeddedHlsl)
                {
                    if (embedded.Parse != null) { CollectHlsl(source, embedded.Parse, Add, AddSpan, cancellation); }
                }
            }
            else if (analysis.Hlsl != null)
            {
                CollectHlsl(source, analysis.Hlsl, Add, AddSpan, cancellation);
            }

            results.Sort((a, b) => a.StartLine != b.StartLine ? a.StartLine.CompareTo(b.StartLine) : a.EndLine.CompareTo(b.EndLine));
            return results;
        }

        private static void CollectShaderLab(ShaderLabNode root, Action<TextSpan, string?> addSpan, CancellationToken cancellation)
        {
            var stack = new Stack<ShaderLabNode>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                ShaderLabNode node = stack.Pop();
                switch (node.Kind)
                {
                    case ShaderLabNodeKind.Shader:
                    case ShaderLabNodeKind.Properties:
                    case ShaderLabNodeKind.SubShader:
                    case ShaderLabNodeKind.Pass:
                    case ShaderLabNodeKind.Tags:
                    case ShaderLabNodeKind.Stencil:
                    case ShaderLabNodeKind.HlslProgram:
                    case ShaderLabNodeKind.HlslInclude:
                    case ShaderLabNodeKind.CgProgram:
                    case ShaderLabNodeKind.CgInclude:
                    case ShaderLabNodeKind.GlslProgram:
                    case ShaderLabNodeKind.GlslInclude:
                        addSpan(node.Span, null);
                        break;
                }
                foreach (SyntaxNode element in node.Elements)
                {
                    if (element is ShaderLabNode child) { stack.Push(child); }
                }
            }
        }

        private static void CollectHlsl(TextSnapshot source, HlslParseResult parse, Action<int, int, string?> add, Action<TextSpan, string?> addSpan, CancellationToken cancellation)
        {
            // Structural HLSL blocks
            var stack = new Stack<HlslNode>();
            stack.Push(parse.Root);
            while (stack.Count > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                HlslNode node = stack.Pop();
                if (node.Kind is HlslNodeKind.Struct or HlslNodeKind.ConstantBuffer or HlslNodeKind.Function or HlslNodeKind.Block or HlslNodeKind.SwitchStatement)
                {
                    addSpan(node.Span, null);
                }
                foreach (SyntaxNode element in node.Elements)
                {
                    if (element is HlslNode child) { stack.Push(child); }
                }
            }

            // Preprocessor #if/#ifdef/#ifndef..#elif/#else..#endif and #region..#endregion
            var conditionalStack = new Stack<int>();
            var regionStack = new Stack<int>();
            foreach (HlslDirective directive in parse.Lex.Directives)
            {
                cancellation.ThrowIfCancellationRequested();
                int line = source.GetPosition(directive.Token.Span.Start).Line;
                switch (directive.Name)
                {
                    case "if":
                    case "ifdef":
                    case "ifndef":
                        conditionalStack.Push(line);
                        break;
                    case "elif":
                    case "else":
                        if (conditionalStack.Count > 0)
                        {
                            int prevStart = conditionalStack.Pop();
                            if (line - 1 > prevStart) { add(prevStart, line - 1, "region"); }
                            conditionalStack.Push(line);
                        }
                        break;
                    case "endif":
                        if (conditionalStack.Count > 0)
                        {
                            int start = conditionalStack.Pop();
                            if (line - 1 > start) { add(start, line - 1, "region"); }
                        }
                        break;
                    case "region":
                        regionStack.Push(line);
                        break;
                    case "endregion":
                        if (regionStack.Count > 0)
                        {
                            int start = regionStack.Pop();
                            if (line > start) { add(start, line, "region"); }
                        }
                        break;
                }
            }

            // Block comments and consecutive line comment runs
            int runStart = -1;
            int runEnd = -1;
            foreach (HlslToken token in parse.Lex.Tokens)
            {
                cancellation.ThrowIfCancellationRequested();
                foreach (HlslTrivia trivia in token.LeadingTrivia)
                {
                    if (trivia.Kind == HlslTriviaKind.BlockComment)
                    {
                        if (runEnd > runStart && runStart >= 0) { add(runStart, runEnd, "comment"); }
                        runStart = -1; runEnd = -1;
                        addSpan(trivia.Span, "comment");
                    }
                    else if (trivia.Kind == HlslTriviaKind.LineComment)
                    {
                        int line = source.GetPosition(trivia.Span.Start).Line;
                        if (runStart < 0) { runStart = line; runEnd = line; }
                        else if (line == runEnd + 1) { runEnd = line; }
                        else
                        {
                            if (runEnd > runStart) { add(runStart, runEnd, "comment"); }
                            runStart = line; runEnd = line;
                        }
                    }
                }
                if (runEnd > runStart && runStart >= 0) { add(runStart, runEnd, "comment"); }
                runStart = -1; runEnd = -1;
            }
        }
    }
}
