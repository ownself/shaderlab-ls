using System;
using System.Collections.Generic;
using System.Linq;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.LanguageServer.Analysis
{
    internal static class AlternativeFunctionHeaders
    {
        internal static void Extract(HlslParseResult parse, string query, Action tick, Action<HlslToken, TextSpan> candidate)
        {
            var tokens = parse.Lex.Tokens;
            bool possibleHead = false;
            for (int i = 2; i + 1 < tokens.Count; i++)
            {
                tick();
                // Necessary condition: every supported head starts immediately after
                // its branch directive with a return type, written name, and '('.
                if (tokens[i].Kind == HlslTokenKind.Identifier && tokens[i].Text == query &&
                    tokens[i - 2].Kind == HlslTokenKind.Directive && tokens[i + 1].Text == "(") { possibleHead = true; break; }
            }
            if (!possibleHead) { return; }
            var directives = new Dictionary<int, HlslDirective>();
            foreach (var directive in parse.Lex.Directives) { tick(); directives.Add(directive.Token.Span.Start, directive); }
            int braces = 0;
            for (int i = 0; i < tokens.Count; i++)
            {
                tick(); var start = tokens[i];
                if (start.Text == "{") { braces++; }
                if (start.Text == "}") { braces--; }
                if (braces != 0 || !directives.TryGetValue(start.Span.Start, out var opening) || opening.Name != "if") { continue; }
                var heads = new List<(HlslToken Name, TextSpan Header)>();
                int cursor = i + 1; bool hasElse = false; bool valid = true;
                while (cursor < tokens.Count)
                {
                    int first = cursor;
                    while (cursor < tokens.Count && tokens[cursor].Kind != HlslTokenKind.Directive && tokens[cursor].Text != "{" && tokens[cursor].Text != "}" && tokens[cursor].Kind != HlslTokenKind.EndOfFile) { tick(); cursor++; }
                    if (cursor - first > 256 || cursor == tokens.Count || !Header(tokens, first, cursor, query, tick, out var name)) { valid = false; break; }
                    var header = new TextSpan(tokens[first].Span.Start, tokens[cursor - 1].Span.End - tokens[first].Span.Start);
                    if (parse.Lex.Diagnostics.Any(d => { tick(); return d.Span.Start >= header.Start && d.Span.Start < header.End; })) { valid = false; break; }
                    heads.Add((name!, header));
                    if (!directives.TryGetValue(tokens[cursor].Span.Start, out var separator)) { valid = false; break; }
                    tick();
                    if (separator.Name == "endif") { cursor++; break; }
                    if (hasElse || separator.Name != "elif" && separator.Name != "else") { valid = false; break; }
                    hasElse = separator.Name == "else"; cursor++;
                }
                if (!valid || !hasElse || heads.Count < 2 || cursor >= tokens.Count || tokens[cursor].Text != "{" ||
                    !tokens[cursor].BranchPath.SequenceEqual(start.BranchPath)) { continue; }
                // Independently complete heads, not a synthesized function or shared-body binding.
                foreach (var head in heads) { tick(); candidate(head.Name, head.Header); }
            }
        }
        private static bool Header(IReadOnlyList<HlslToken> tokens, int start, int end, string query, Action tick, out HlslToken? name)
        {
            name = null;
            bool Type(HlslToken t) => t.Kind == HlslTokenKind.Identifier || t.Kind == HlslTokenKind.Keyword &&
                (t.Text == "void" || t.Text.StartsWith("float", StringComparison.Ordinal) || t.Text.StartsWith("half", StringComparison.Ordinal) || t.Text == "int" || t.Text == "uint" || t.Text == "bool");
            if (end - start < 5 || !Type(tokens[start]) || tokens[start + 1].Kind != HlslTokenKind.Identifier || tokens[start + 1].Text != query || tokens[start + 2].Text != "(") { return false; }
            name = tokens[start + 1];
            for (int i = start; i < end; i++) { tick(); if (tokens[i].IsMissing || !tokens[i].BranchPath.SequenceEqual(name.BranchPath)) { return false; } }
            int position = start + 3;
            while (position < end && tokens[position].Text != ")")
            {
                tick();
                if (position + 1 >= end || !Type(tokens[position]) || tokens[position + 1].Kind != HlslTokenKind.Identifier) { return false; }
                position += 2;
                if (position < end && tokens[position].Text == ",") { position++; if (position == end || tokens[position].Text == ")") { return false; } }
                else if (position == end || tokens[position].Text != ")") { return false; }
            }
            if (position >= end || tokens[position++].Text != ")") { return false; }
            if (position + 2 == end && tokens[position].Text == ":" && tokens[position + 1].Kind == HlslTokenKind.Identifier) { position += 2; }
            return position == end;
        }
    }
}
