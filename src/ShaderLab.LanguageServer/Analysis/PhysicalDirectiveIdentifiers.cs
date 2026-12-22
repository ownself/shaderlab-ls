using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.LanguageServer.Analysis
{
    // Retokenize only lexer-established directive arguments. Spans remain document-absolute.
    internal static class PhysicalDirectiveIdentifiers
    {
        internal static IReadOnlyList<HlslToken> Tokens(HlslSource source, HlslDirective directive, CancellationToken cancellation, Action tick, Action<int> charge)
        {
            if (directive.ArgumentsSpan.Length > 4096) { return Array.Empty<HlslToken>(); }
            var lex = HlslLexer.Lex(new HlslSource(source.Document, directive.ArgumentsSpan), cancellation, 4096);
            charge(lex.Tokens.Count);
            foreach (var token in lex.Tokens) { tick(); }
            return lex.Diagnostics.Count == 0 ? lex.Tokens.Where(t => t.Kind != HlslTokenKind.EndOfFile).ToArray() : Array.Empty<HlslToken>();
        }
        internal static HlslToken? Use(HlslDirective directive, IReadOnlyList<HlslToken> tokens, int offset, Action tick)
        {
            var use = tokens.FirstOrDefault(t => { tick(); return t.Span.Contains(offset); });
            if (use?.Kind != HlslTokenKind.Identifier || use.Text == "defined") { return null; }
            if (directive.Name == "if" || directive.Name == "elif") { return use; }
            if (directive.Name == "ifdef" || directive.Name == "ifndef") { return tokens.Count == 1 ? use : null; }
            if (directive.Name != "define" || tokens.Count == 0 || ReferenceEquals(use, tokens[0])) { return null; }
            int replacement = 1;
            var formals = new HashSet<string>(StringComparer.Ordinal);
            if (tokens.Count > 1 && tokens[1].Text == "(" && tokens[0].Span.End == tokens[1].Span.Start)
            {
                replacement = 2; bool parameter = true;
                while (replacement < tokens.Count && tokens[replacement].Text != ")")
                {
                    tick(); var token = tokens[replacement++];
                    if (parameter) { if (token.Kind != HlslTokenKind.Identifier || !formals.Add(token.Text)) { return null; } }
                    else if (token.Text != ",") { return null; }
                    parameter = !parameter;
                }
                if (replacement >= tokens.Count || parameter && formals.Count != 0) { return null; }
                replacement++;
            }
            if (formals.Contains(use.Text)) { return null; }
            for (int i = replacement; i < tokens.Count; i++) { tick(); if (ReferenceEquals(use, tokens[i])) { return use; } }
            return null;
        }
        internal static IEnumerable<HlslToken> Keywords(HlslDirective directive, IReadOnlyList<HlslToken> tokens, Action tick)
        {
            if (directive.Name != "pragma" || tokens.Count < 3 || tokens[0].Text != "multi_compile") { yield break; }
            foreach (var token in tokens) { tick(); if (token.Kind != HlslTokenKind.Identifier) { yield break; } }
            foreach (var token in tokens.Skip(1)) { tick(); if (token.Text != "_" && token.Text != "__") { yield return token; } }
        }
    }
}
