using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Semantics;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.LanguageServer.Features
{
    public static class DocumentHighlightProvider
    {
        private const int MaximumHighlights = 512;

        public static List<DocumentHighlight> Build(DocumentAnalysis analysis, int offset, CancellationToken cancellation = default)
        {
            ArgumentNullException.ThrowIfNull(analysis);
            cancellation.ThrowIfCancellationRequested();

            HlslSemanticResult? entry = HlslFeatureProvider.Entry(analysis, offset);
            if (entry != null)
            {
                return BuildHlslHighlights(analysis.Source, entry, offset, cancellation);
            }
            if (analysis.Parse != null)
            {
                return BuildShaderLabPropertyHighlights(analysis, offset, cancellation);
            }
            return new List<DocumentHighlight>();
        }

        private static List<DocumentHighlight> BuildHlslHighlights(TextSnapshot source, HlslSemanticResult entry, int offset, CancellationToken cancellation)
        {
            var tokens = entry.Parse.Lex.Tokens;
            int tokenIndex = FindTokenIndex(tokens, offset);
            if (tokenIndex < 0) { return new List<DocumentHighlight>(); }
            HlslToken selected = tokens[tokenIndex];
            if (selected.Kind != HlslTokenKind.Identifier || selected.IsMissing) { return new List<DocumentHighlight>(); }

            var results = new List<DocumentHighlight>();
            var seen = new HashSet<TextSpan>();

            // Try semantic binding first (exact symbol declaration + bound references in current unit).
            var targets = new List<HlslSymbol>();
            foreach (var symbol in entry.Symbols)
            {
                cancellation.ThrowIfCancellationRequested();
                if (symbol.Declaration.Equals(selected.Span)) { targets.Add(symbol); break; }
            }
            if (targets.Count == 0)
            {
                foreach (var binding in entry.Bindings)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (binding.Span.Equals(selected.Span) && binding.Candidates.Count != 0)
                    {
                        targets.AddRange(binding.Candidates);
                        break;
                    }
                }
            }

            if (targets.Count != 0)
            {
                var targetSet = new HashSet<HlslSymbol>(targets);
                foreach (var target in targetSet)
                {
                    if (results.Count >= MaximumHighlights) { break; }
                    if (target.Declaration.Length > 0 && seen.Add(target.Declaration))
                    {
                        results.Add(new DocumentHighlight
                        {
                            Range = LspRange.From(source, target.Declaration),
                            Kind = 3 // Write (declaration)
                        });
                    }
                }
                foreach (var binding in entry.Bindings)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (results.Count >= MaximumHighlights) { break; }
                    if (!binding.Candidates.Any(c => targetSet.Contains(c))) { continue; }
                    if (!seen.Add(binding.Span)) { continue; }
                    int idx = FindTokenIndex(tokens, binding.Span.Start);
                    bool write = idx >= 0 && IsAssignmentTarget(tokens, idx);
                    results.Add(new DocumentHighlight
                    {
                        Range = LspRange.From(source, binding.Span),
                        Kind = write ? 3 : 2 // Write : Read
                    });
                }
                results.Sort((a, b) => ComparePositions(a.Range.Start, b.Range.Start));
                return results;
            }

            // Conservative fallback for external/included symbols or macros within the same HLSL unit: Text (1).
            string name = selected.Text;
            for (int i = 0; i < tokens.Count && results.Count < MaximumHighlights; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                HlslToken t = tokens[i];
                if (t.Kind == HlslTokenKind.Identifier && !t.IsMissing && t.Text == name && seen.Add(t.Span))
                {
                    results.Add(new DocumentHighlight
                    {
                        Range = LspRange.From(source, t.Span),
                        Kind = 1 // Text
                    });
                }
            }
            return results;
        }

        private static List<DocumentHighlight> BuildShaderLabPropertyHighlights(DocumentAnalysis analysis, int offset, CancellationToken cancellation)
        {
            var results = new List<DocumentHighlight>();
            if (analysis.Parse == null) { return results; }
            var tokens = analysis.Parse.Lex.Tokens;
            SyntaxToken? selected = HlslTokenLookup.FindSyntaxToken(tokens, offset);
            if (selected == null || selected.Kind != SyntaxKind.IdentifierToken) { return results; }
            string name = selected.Text;

            // Only highlight declared ShaderLab Properties when cursor is on a declared property name or [Property] reference.
            var propertyDeclSpans = new HashSet<TextSpan>();
            var stack = new Stack<ShaderLabNode>();
            stack.Push(analysis.Parse.Root);
            while (stack.Count > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                var node = stack.Pop();
                if (node.Kind == ShaderLabNodeKind.Property)
                {
                    foreach (var el in node.Elements)
                    {
                        if (el is SyntaxToken tok && tok.Kind == SyntaxKind.IdentifierToken)
                        {
                            if (tok.Text == name) { propertyDeclSpans.Add(tok.Span); }
                            break;
                        }
                    }
                }
                foreach (var el in node.Elements) { if (el is ShaderLabNode child) { stack.Push(child); } }
            }
            if (propertyDeclSpans.Count == 0) { return results; }

            var seen = new HashSet<TextSpan>();
            foreach (var span in propertyDeclSpans)
            {
                if (seen.Add(span))
                {
                    results.Add(new DocumentHighlight { Range = LspRange.From(analysis.Source, span), Kind = 3 });
                }
            }
            for (int i = 1; i + 1 < tokens.Count && results.Count < MaximumHighlights; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (tokens[i].Kind == SyntaxKind.IdentifierToken && tokens[i].Text == name &&
                    tokens[i - 1].Text == "[" && tokens[i + 1].Text == "]" && seen.Add(tokens[i].Span))
                {
                    results.Add(new DocumentHighlight { Range = LspRange.From(analysis.Source, tokens[i].Span), Kind = 2 });
                }
            }
            foreach (var embedded in analysis.EmbeddedHlsl)
            {
                if (embedded.Parse == null) { continue; }
                foreach (var tok in embedded.Parse.Lex.Tokens)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (results.Count >= MaximumHighlights) { break; }
                    if (tok.Kind == HlslTokenKind.Identifier && tok.Text == name && seen.Add(tok.Span))
                    {
                        results.Add(new DocumentHighlight { Range = LspRange.From(analysis.Source, tok.Span), Kind = 2 });
                    }
                }
            }
            results.Sort((a, b) => ComparePositions(a.Range.Start, b.Range.Start));
            return results;
        }

        private static bool IsAssignmentTarget(IReadOnlyList<HlslToken> tokens, int index)
        {
            if (index + 1 >= tokens.Count) { return false; }
            string next = tokens[index + 1].Text;
            return next is "=" or "+=" or "-=" or "*=" or "/=" or "%=" or "&=" or "|=" or "^=" or "<<=" or ">>=" or "++" or "--";
        }

        private static int FindTokenIndex(IReadOnlyList<HlslToken> tokens, int offset) =>
            HlslTokenLookup.FindIndex(tokens, offset, allowImmediateEnd: true);

        private static int ComparePositions(LspPosition a, LspPosition b)
        {
            return a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Character.CompareTo(b.Character);
        }
    }
}
