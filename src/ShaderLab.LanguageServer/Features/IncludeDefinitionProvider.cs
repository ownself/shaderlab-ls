using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Features
{
    public static class IncludeDefinitionProvider
    {
        // Physical written-dependency navigation, not proof of active semantic visibility.
        // A file target has no declaration span: its Location is the zero-width origin.
        public static List<Location>? Definitions(DocumentAnalysis analysis, int offset, WorkspaceFileProvider provider, IncludeConfiguration configuration, CancellationToken cancellation = default, DependencySnapshot? dependencies = null)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!Uri.TryCreate(analysis.Document.Uri, UriKind.Absolute, out var uri) || !uri.IsFile) { return null; }
            IEnumerable<HlslSource> sources = analysis.Hlsl != null ? new[] { analysis.Hlsl.Lex.Source } :
                analysis.Document.LanguageId.Equals("shaderlab", StringComparison.OrdinalIgnoreCase)
                    ? ShaderLabLexer.Lex(analysis.Source, cancellation).Tokens.Where(t => t.Kind == SyntaxKind.EmbeddedCodeToken).Select(t => new HlslSource(analysis.Source, t.Span))
                    : Array.Empty<HlslSource>();
            foreach (var source in sources)
            {
                if (offset < source.ContentSpan.Start || offset >= source.ContentSpan.End) { continue; }
                foreach (var directive in HlslLexer.Lex(source, cancellation).Directives)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (directive.Name != "include" && directive.Name != "include_with_pragmas") { continue; }
                    int start = directive.ArgumentsSpan.Start, end = directive.ArgumentsSpan.End;
                    string text = analysis.Source.Text;
                    while (start < end && char.IsWhiteSpace(text[start])) { start++; }
                    if (start >= end || text[start] != '"') { continue; }
                    int close = text.IndexOf('"', start + 1, end - start - 1);
                    if (close < 0 || offset <= start || offset >= close) { continue; }
                    var result = new List<Location>();
                    // Fresh resolution for every request, including metadata and overlays.
                    var resolution = new IncludeResolver(provider).Resolve(uri.LocalPath, text.Substring(start + 1, close - start - 1), false, configuration, dependencies, cancellation);
                    cancellation.ThrowIfCancellationRequested();
                    if (resolution.File != null) { result.Add(new Location { Uri = resolution.File.Uri, Range = new LspRange() }); }
                    return result;
                }
            }
            return null;
        }
    }
}
