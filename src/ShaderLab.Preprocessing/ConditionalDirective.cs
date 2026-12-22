using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.Preprocessing
{
    /// <summary>Logical directive text with physical document boundaries; original syntax remains untouched.</summary>
    internal sealed class ConditionalDirective
    {
        private sealed record CachedEntry(string Uri, DefineContinuationPolicy Policy, List<ConditionalDirective> Directives, List<string> Diagnostics, GuardedAnalysisStatus Status);
        private static readonly ConditionalWeakTable<TextSnapshot, List<CachedEntry>> DirectiveCache = new();

        private ConditionalDirective(MacroToken token, string name, string arguments)
        { Token = token; Name = name; Arguments = arguments; }
        internal MacroToken Token { get; }
        internal string Name { get; }
        internal string Arguments { get; }
        internal static List<ConditionalDirective> Read(HlslSource source, string uri, CancellationToken cancellation, out List<string> diagnostics)
        { return Read(source, uri, cancellation, out diagnostics, out _); }
        internal static List<ConditionalDirective> Read(HlslSource source, string uri, CancellationToken cancellation, out List<string> diagnostics, out GuardedAnalysisStatus status, DefineContinuationPolicy defineContinuationPolicy = DefineContinuationPolicy.Strict)
        {
            bool fullDoc = source.ContentSpan.Start == 0 && source.ContentSpan.Length == source.Document.Length;
            if (fullDoc && DirectiveCache.TryGetValue(source.Document, out var entries))
            {
                cancellation.ThrowIfCancellationRequested();
                lock (entries)
                {
                    foreach (var entry in entries)
                    {
                        if (entry.Policy == defineContinuationPolicy && entry.Uri == uri)
                        {
                            diagnostics = new List<string>(entry.Diagnostics);
                            status = entry.Status;
                            return entry.Directives;
                        }
                    }
                }
            }

            var logical = new SplicedSource(source.Document.Text, source.ContentSpan.Start, source.ContentSpan.Length, cancellation, defineContinuationPolicy);
            var lex = HlslLexer.Lex(HlslSource.FromDocument(new TextSnapshot(logical.Text, source.Document.Version)), cancellation);
            status = lex.Diagnostics.Count == 0 ? GuardedAnalysisStatus.Accepted : lex.Diagnostics.All(d => d.Code == HlslDiagnosticCode.MissingEndif || d.Code == HlslDiagnosticCode.UnterminatedComment || d.Code == HlslDiagnosticCode.UnterminatedLiteral) ? GuardedAnalysisStatus.Incomplete : GuardedAnalysisStatus.Unsupported;
            diagnostics = lex.Diagnostics.Select(d => d.Message).Take(64).ToList();
            var result = new List<ConditionalDirective>();
            foreach (var directive in lex.Directives)
            {
                cancellation.ThrowIfCancellationRequested();
                result.Add(new ConditionalDirective(logical.Token(directive.Token.Text, uri, directive.Token.Span), directive.Name,
                    logical.Text.Substring(directive.ArgumentsSpan.Start, directive.ArgumentsSpan.Length)));
            }
            if (fullDoc)
            {
                var bucket = DirectiveCache.GetOrCreateValue(source.Document);
                lock (bucket)
                {
                    if (bucket.Count < 8)
                    {
                        bucket.Add(new CachedEntry(uri, defineContinuationPolicy, result, new List<string>(diagnostics), status));
                    }
                }
            }
            return result;
        }
    }
}
