using System;
using System.Collections.Generic;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.LanguageServer.Analysis
{
    /// <summary>Shared O(log N) token lookup primitives over sorted syntax/HLSL token streams.</summary>
    internal static class HlslTokenLookup
    {
        internal static int FindIndex(IReadOnlyList<HlslToken> tokens, int offset, bool allowImmediateEnd = false, Action? tick = null)
        {
            int lo = 0;
            int hi = tokens.Count - 1;
            while (lo <= hi)
            {
                tick?.Invoke();
                int mid = lo + ((hi - lo) >> 1);
                HlslToken t = tokens[mid];
                if (offset < t.Span.Start) { hi = mid - 1; }
                else if (offset >= t.Span.End) { lo = mid + 1; }
                else { return mid; }
            }
            if (allowImmediateEnd && offset > 0 && lo > 0 && tokens[lo - 1].Span.End == offset)
            {
                return lo - 1;
            }
            return -1;
        }

        internal static HlslToken? FindToken(IReadOnlyList<HlslToken> tokens, int offset, bool allowImmediateEnd = false, Action? tick = null)
        {
            int index = FindIndex(tokens, offset, allowImmediateEnd, tick);
            return index >= 0 ? tokens[index] : null;
        }

        internal static SyntaxToken? FindSyntaxToken(IReadOnlyList<SyntaxToken> tokens, int offset)
        {
            int lo = 0;
            int hi = tokens.Count - 1;
            while (lo <= hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                SyntaxToken t = tokens[mid];
                if (offset < t.Span.Start) { hi = mid - 1; }
                else if (offset >= t.Span.End) { lo = mid + 1; }
                else { return t; }
            }
            return null;
        }
    }
}
