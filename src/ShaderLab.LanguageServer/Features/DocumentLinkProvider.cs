using System;
using System.Collections.Generic;
using System.IO;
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
    public static class DocumentLinkProvider
    {
        private const int MaximumLinks = 512;

        public static List<DocumentLink> Build(
            DocumentAnalysis analysis,
            WorkspaceFileProvider provider,
            IncludeConfiguration? configuration,
            CancellationToken cancellation = default,
            DependencySnapshot? dependencies = null)
        {
            ArgumentNullException.ThrowIfNull(analysis);
            cancellation.ThrowIfCancellationRequested();
            var links = new List<DocumentLink>();
            if (!Uri.TryCreate(analysis.Document.Uri, UriKind.Absolute, out var uri) || !uri.IsFile) { return links; }
            string? directory = Path.GetDirectoryName(uri.LocalPath);
            IncludeConfiguration? effectiveConfig = configuration ?? (string.IsNullOrEmpty(directory) ? null : new IncludeConfiguration(directory));
            if (effectiveConfig == null) { return links; }

            var sources = new List<HlslSource>();
            if (analysis.Hlsl != null)
            {
                sources.Add(analysis.Hlsl.Lex.Source);
            }
            else if (analysis.EmbeddedHlsl.Count != 0)
            {
                foreach (var embedded in analysis.EmbeddedHlsl)
                {
                    if (embedded.Parse != null) { sources.Add(embedded.Parse.Lex.Source); }
                }
            }
            else if (analysis.Document.LanguageId.Equals("shaderlab", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var token in ShaderLabLexer.Lex(analysis.Source, cancellation).Tokens)
                {
                    if (token.Kind == SyntaxKind.EmbeddedCodeToken) { sources.Add(new HlslSource(analysis.Source, token.Span)); }
                }
            }

            var resolver = new IncludeResolver(provider);
            string text = analysis.Source.Text;
            foreach (var source in sources)
            {
                cancellation.ThrowIfCancellationRequested();
                IReadOnlyList<HlslDirective> directives = analysis.Hlsl != null && ReferenceEquals(source, analysis.Hlsl.Lex.Source)
                    ? analysis.Hlsl.Lex.Directives
                    : HlslLexer.Lex(source, cancellation).Directives;
                foreach (var directive in directives)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (links.Count >= MaximumLinks) { return links; }
                    if (directive.Name != "include" && directive.Name != "include_with_pragmas") { continue; }
                    int start = directive.ArgumentsSpan.Start;
                    int end = directive.ArgumentsSpan.End;
                    while (start < end && char.IsWhiteSpace(text[start])) { start++; }
                    if (start >= end) { continue; }
                    char open = text[start];
                    char closeChar;
                    bool angled;
                    if (open == '"') { closeChar = '"'; angled = false; }
                    else if (open == '<') { closeChar = '>'; angled = true; }
                    else { continue; }
                    int close = text.IndexOf(closeChar, start + 1, end - start - 1);
                    if (close <= start + 1) { continue; }
                    string targetPath = text.Substring(start + 1, close - start - 1);
                    var resolution = resolver.Resolve(uri.LocalPath, targetPath, angled, effectiveConfig, dependencies, cancellation);
                    if (resolution.File == null) { continue; }
                    links.Add(new DocumentLink
                    {
                        Range = LspRange.From(analysis.Source, new TextSpan(start + 1, close - start - 1)),
                        Target = resolution.File.Uri,
                        Tooltip = resolution.File.Path
                    });
                }
            }
            return links;
        }
    }
}
