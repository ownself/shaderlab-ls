using System;
using System.Linq;
using System.Threading;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis;

internal static class DeclarationMacroNavigation
{
    internal static bool IsStructMacroSite(DocumentAnalysis host, int offset, CancellationToken cancellation)
    {
        var parse = host.Hlsl ?? host.EmbeddedHlsl.FirstOrDefault(e => e.Program.ContentSpan.Contains(offset))?.Parse;
        if (parse == null) { return false; }
        var use = parse.Lex.Tokens.FirstOrDefault(t => t.Kind == HlslTokenKind.Identifier && t.Span.Contains(offset));
        if (use == null) { return false; }
        foreach (var structure in parse.Root.Elements.OfType<HlslNode>().Where(n => n.Kind == HlslNodeKind.Struct && n.Span.Contains(offset)))
        {
            cancellation.ThrowIfCancellationRequested();
            var position = parse.Lex.Source.Document.GetPosition(use.Span.Start);
            // Only the first token of its physical line; no receiver/member names,
            // field names or macro arguments can masquerade as a declaration macro.
            return !parse.Lex.Tokens.Any(t => t.Span.Start < use.Span.Start && parse.Lex.Source.Document.GetPosition(t.Span.Start).Line == position.Line);
        }
        return false;
    }
    internal static ExploratoryDefinitionResult? Query(DocumentAnalysis host, int offset, WorkspaceFileProvider files, IncludeConfiguration configuration, CancellationToken cancellation, Func<Action, System.Collections.Generic.IReadOnlyList<DocumentAnalysis>>? consumers = null)
    {
        if (!IsStructMacroSite(host, offset, cancellation)) { return null; }
        var result = ExploratoryDefinition.QueryMacroSpelling(host, offset, files, configuration, cancellation, consumers);
        if (result.Locations.Count == 0 || result.Status.Candidates.Any(c => c.Kind != "Macro")) { return null; }
        result.Status.Outcome = "PotentialDeclarationMacroDefinition";
        return result;
    }
}
