using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis;

// Explicit original-source provenance only. Never used by rename/references,
// diagnostics, overload selection or semantic type inference.
internal static class WrittenMacroParameter
{
    internal static ExploratoryDefinitionResult? Query(DocumentAnalysis host, int offset, WorkspaceFileProvider files, IncludeConfiguration configuration, CancellationToken cancellation)
    {
        var parse = host.Hlsl ?? host.EmbeddedHlsl.FirstOrDefault(e => e.Program.ContentSpan.Contains(offset))?.Parse;
        if (parse == null) { return null; }
        int useIndex = HlslTokenLookup.FindIndex(parse.Lex.Tokens, offset);
        if (useIndex < 0 || parse.Lex.Tokens[useIndex].Kind != HlslTokenKind.Identifier) { return null; }
        var use = parse.Lex.Tokens[useIndex];
        if (useIndex > 0 && parse.Lex.Tokens[useIndex - 1].Text is "." or "->" or "::") { return null; }
        var budget = new WorkBudget(100000, "Written parameter provenance budget exceeded.", cancellation, workspaceLimitException: true);
        void Tick() => budget.Tick();
        try
        {
            var view = MacroFunctionNavigation.Find(parse, offset, Tick);
            if (view == null) { return null; }
            var parameters = view.WrittenParameters(use.Text, offset, Tick);
            if (parameters.Count == 0) { return null; }
            // Discover the actual wrapper spelling's heads in the same bounded literal
            // graph. Do not infer a function from an arbitrary call followed by braces.
            var macroToken = parse.Lex.Tokens.FirstOrDefault(t => t.Text == view.Macro && t.Kind == HlslTokenKind.Identifier);
            if (macroToken == null) { return null; }
            var discovery = ExploratoryDefinition.Query(host, macroToken.Span.Start, files, configuration, cancellation);
            if (discovery.Status.Candidates.Count == 0) { return null; }
            foreach (var candidate in discovery.Status.Candidates)
            {
                Tick();
                if (candidate.Kind != "Macro" || !Uri.TryCreate(candidate.Location.Uri, UriKind.Absolute, out var uri) || !uri.IsFile) { return null; }
                var file = discovery.Reads.Read(uri.LocalPath, cancellation);
                if (file == null) { return null; }
                var lex = HlslLexer.Lex(file.Snapshot, cancellation);
                var directive = lex.Directives.FirstOrDefault(d => d.Token.Span.Start == file.Snapshot.GetOffset(new ShaderLab.Text.TextPosition(candidate.Header.Start.Line, candidate.Header.Start.Character)));
                if (directive == null || !MacroFunctionNavigation.Compatible(lex.Source, directive, cancellation, Tick, _ => Tick())) { return null; }
            }
            discovery.Status.Candidates.Clear(); discovery.Status.Locations.Clear();
            foreach (var parameter in parameters)
            {
                Tick(); var location = new Location { Uri = host.Document.Uri, Range = LspRange.From(host.Source, parameter.Span) };
                discovery.Status.Locations.Add(location);
                discovery.Status.Candidates.Add(new DefinitionCandidate { Kind = "Parameter", Location = location, Header = location.Range,
                    Signature = view.WrittenParameterType(parameter, Tick) + " " + parameter.Text, BranchPath = parameter.BranchPath.ToList(), Owner = "Original written macro-header parameter" });
            }
            discovery.Status.Outcome = "PotentialWrittenParameterOrigin";
            discovery.Status.PhysicalUse = use.Span;
            discovery.Status.CandidateCount = parameters.Count;
            discovery.Status.Gaps.Add(new DefinitionGap { Kind = "UnexpandedBody", Reason = "Original written parameter origin only; macro arguments may be erased or rewritten, body macros may introduce shadowing. Not a compiler-effective reference or inferred type." });
            return discovery;
        }
        catch (WorkspaceResourceLimitException) { return null; }
        catch (ArgumentException) { return null; }
    }
}
