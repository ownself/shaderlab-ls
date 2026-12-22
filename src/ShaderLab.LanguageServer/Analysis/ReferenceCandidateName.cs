using System.Threading;
using ShaderLab.Text;

namespace ShaderLab.LanguageServer.Analysis
{
    // Bounded written spelling is only a postings candidate filter. Guarded lookup,
    // physical mapping and canonical symbol identity still authenticate every result.
    internal static class ReferenceCandidateName
    {
        internal static string? At(TextSnapshot source, int offset, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            // Match HlslLexer's UTF-16 identifier predicates exactly. An ASCII
            // prefix of a Unicode identifier is not a safe exclusion hint.
            static bool Start(char c) => c == '_' || char.IsLetter(c);
            static bool Part(char c) => Start(c) || char.IsDigit(c);
            if (offset < 0 || offset >= source.Length || !Part(source.Text[offset])) { return null; }
            int start = offset, end = offset + 1;
            while (start > 0 && Part(source.Text[start - 1]))
            {
                token.ThrowIfCancellationRequested();
                if (end - start >= 128) { return null; }
                start--;
            }
            if (!Start(source.Text[start])) { return null; }
            while (end < source.Length && Part(source.Text[end]))
            {
                token.ThrowIfCancellationRequested();
                if (end - start >= 128) { return null; }
                end++;
            }
            return source.Text.Substring(start, end - start);
        }
    }
}
