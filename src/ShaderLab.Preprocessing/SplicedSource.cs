using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using ShaderLab.Text;

namespace ShaderLab.Preprocessing
{
    /// <summary>Translation-phase line splicing with an exact original UTF-16 map.</summary>
    internal sealed class SplicedSource
    {
        private readonly List<int> offsets = new List<int>();
        private readonly int end;
        public SplicedSource(string text, int start, int length, CancellationToken cancellation, DefineContinuationPolicy policy = DefineContinuationPolicy.Strict)
        {
            end = start + length;
            var boundaries = new HashSet<int>();
            if (policy == DefineContinuationPolicy.UnityObjectDefineContinuation)
            {
                // Only the written directive-name boundary; no general whitespace insertion.
                var lex = ShaderLab.Syntax.Hlsl.HlslLexer.Lex(new ShaderLab.Syntax.Hlsl.HlslSource(new TextSnapshot(text, 0), new TextSpan(start, length)), cancellation);
                foreach (var directive in lex.Directives)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (directive.Name != "define") { continue; }
                    int p = directive.ArgumentsSpan.Start;
                    while (p < end && (text[p] == ' ' || text[p] == '	')) { p++; }
                    bool First(char c) => c == '_' || c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z';
                    if (p >= end || !First(text[p])) { continue; }
                    while (p < end && (First(text[p]) || char.IsAsciiDigit(text[p]))) { p++; }
                    int next = p + 1;
                    if (p >= end || text[p] != (char)92 || next >= end) { continue; }
                    if (text[next] == (char)13 && next + 1 < end && text[next + 1] == (char)10) { next += 2; }
                    else if (text[next] == (char)10) { next++; } else { continue; }
                    if (next < end && First(text[next])) { boundaries.Add(p); }
                }
            }
            StringBuilder result = new StringBuilder();
            for (int i = start; i < end; i++)
            {
                if ((i & 1023) == 0) { cancellation.ThrowIfCancellationRequested(); }
                if (text[i] == '\\' && i + 1 < end && (text[i + 1] == '\r' || text[i + 1] == '\n'))
                {
                    if (boundaries.Contains(i)) { offsets.Add(i); result.Append(' '); }
                    i++;
                    if (text[i] == '\r' && i + 1 < end && text[i + 1] == '\n') { i++; }
                    continue;
                }
                offsets.Add(i); result.Append(text[i]);
            }
            Text = result.ToString();
        }
        public string Text { get; }
        public MacroToken Token(string spelling, string uri, TextSpan logical)
        {
            List<TextSpan> parts = new List<TextSpan>();
            for (int i = logical.Start; i < logical.End; i++)
            {
                int offset = offsets[i];
                if (parts.Count > 0 && parts[parts.Count - 1].End == offset)
                { TextSpan last = parts[parts.Count - 1]; parts[parts.Count - 1] = new TextSpan(last.Start, last.Length + 1); }
                else { parts.Add(new TextSpan(offset, 1)); }
            }
            int start = parts.Count == 0 ? end : parts[0].Start;
            int finish = parts.Count == 0 ? end : parts[parts.Count - 1].End;
            return new MacroToken(spelling, uri, new TextSpan(start, finish - start), Array.Empty<MacroOrigin>(), parts.AsReadOnly(), logical);
        }
    }
}
