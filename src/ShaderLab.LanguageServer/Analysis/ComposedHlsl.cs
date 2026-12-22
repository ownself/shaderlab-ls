using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis
{
    public sealed class ComposedHlsl
    {
        private DocumentAnalysis? featureDocument;
        private readonly string? singleUri;
        private readonly HashSet<string>? multipleUris;
        private readonly int singleUriMinStart;
        private readonly int singleUriMaxEnd;
        private ComposedHlsl(HlslSemanticResult semantics, List<(TextSpan Span, MacroToken Origin)> map, DependencySnapshot files, string hostUri, TextSnapshot host)
        {
            Semantics = semantics; Map = map.AsReadOnly(); this.files = files; this.hostUri = hostUri; this.host = host;
            string? onlyUri = null;
            HashSet<string>? uris = null;
            int minStart = int.MaxValue;
            int maxEnd = int.MinValue;
            foreach (var mapped in map)
            {
                string tokenUri = mapped.Origin.Uri;
                if (uris != null) { uris.Add(tokenUri); }
                else if (onlyUri == null) { onlyUri = tokenUri; }
                else if (!string.Equals(onlyUri, tokenUri, StringComparison.Ordinal))
                {
                    uris = new HashSet<string>(StringComparer.Ordinal) { onlyUri, tokenUri };
                    onlyUri = null;
                }
                if (uris == null)
                {
                    foreach (TextSpan part in mapped.Origin.SourceParts)
                    {
                        if (part.Start < minStart) { minStart = part.Start; }
                        if (part.End > maxEnd) { maxEnd = part.End; }
                    }
                }
            }
            singleUri = onlyUri;
            multipleUris = uris;
            singleUriMinStart = minStart;
            singleUriMaxEnd = maxEnd;
        }
        public DocumentAnalysis FeatureDocument => featureDocument ??= new DocumentAnalysis(
            new SourceDocument("shaderlab-expanded:///entry.hlsl", "hlsl", Semantics.Parse.Lex.Source.Document), Semantics);
        internal bool MayContainSourceOffset(string uri, int offset, bool cursor = false)
        {
            if (multipleUris != null) { return multipleUris.Contains(uri); }
            if (singleUri == null || !string.Equals(singleUri, uri, StringComparison.Ordinal)) { return false; }
            if (singleUriMinStart > singleUriMaxEnd) { return false; }
            return offset >= singleUriMinStart && (cursor ? offset <= singleUriMaxEnd : offset < singleUriMaxEnd);
        }
        internal int LowerBoundBySpanStart(int spanStart, Action tick)
        {
            int low = 0, high = Map.Count;
            while (low < high)
            {
                tick();
                int mid = low + ((high - low) >> 1);
                if (Map[mid].Span.Start < spanStart) { low = mid + 1; }
                else { high = mid; }
            }
            return low;
        }
        private readonly DependencySnapshot files;
        private readonly string hostUri;
        private readonly TextSnapshot host;
        public HlslSemanticResult Semantics { get; }
        public IReadOnlyList<(TextSpan Span, MacroToken Origin)> Map { get; }
        public static ComposedHlsl Create(ConditionalCandidate candidate, DependencySnapshot files, string hostUri, TextSnapshot host, CancellationToken cancellation)
        {
            var tokens = candidate.Tokens;
            StringBuilder text = new StringBuilder(tokens.Count * 8);
            var map = new List<(TextSpan, MacroToken)>(tokens.Count);
            foreach (var token in tokens)
            {
                cancellation.ThrowIfCancellationRequested();
                if (text.Length + token.Text.Length + 1 > HlslLexer.MaximumSourceLength) { throw new ArgumentException("Composed source budget exceeded."); }
                int start = text.Length; text.Append(token.Text); map.Add((new TextSpan(start, token.Text.Length), token)); text.Append(' ');
            }
            var parse = HlslParser.Parse(HlslSource.FromDocument(new TextSnapshot(text.ToString(), 0)), cancellation);
            return new ComposedHlsl(HlslBinder.Bind(parse, cancellation), map, files, hostUri, host);
        }
        public IEnumerable<int> Offsets(string uri, int offset, bool cursor = false)
        {
            if (!MayContainSourceOffset(uri, offset, cursor)) { yield break; }
            foreach (var mapped in Map)
            {
                if (mapped.Origin.Uri != uri) { continue; }
                int logical = 0;
                foreach (TextSpan part in mapped.Origin.SourceParts)
                {
                    if (part.Start <= offset && (offset < part.End || cursor && offset == part.End))
                    {
                        yield return mapped.Span.Start + Math.Min(cursor ? mapped.Span.Length : mapped.Span.Length - 1, logical + offset - part.Start);
                        break;
                    }
                    logical += part.Length;
                }
            }
        }
        internal MacroToken? FindOriginToken(int spanStart, Action tick)
        {
            int low = 0, high = Map.Count - 1;
            while (low <= high)
            {
                tick();
                int mid = low + ((high - low) >> 1);
                var mapped = Map[mid];
                if (spanStart < mapped.Span.Start) { high = mid - 1; }
                else if (spanStart >= mapped.Span.End) { low = mid + 1; }
                else { return mapped.Origin; }
            }
            return null;
        }
        public (string Uri, TextSnapshot Source, TextSpan Span)? Original(TextSpan span)
        { return Original(span, () => { }); }
        internal (string Uri, TextSnapshot Source, TextSpan Span)? Original(TextSpan span, Action tick)
        {
            MacroToken? origin = FindOriginToken(span.Start, tick);
            if (origin == null) { return null; }
            TextSnapshot? source = origin.Uri == hostUri ? host : Uri.TryCreate(origin.Uri, UriKind.Absolute, out Uri? uri) && uri.IsFile ? files.Captured(uri.LocalPath)?.Snapshot : null;
            return source == null || origin.Span.End > source.Length ? null : (origin.Uri, source, origin.Span);
        }
    }
}
