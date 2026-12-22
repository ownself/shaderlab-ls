using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis;

// Display-only suggestions from explicit written receiver types. Never attached to
// semantic analysis, rename, diagnostics, or inferred expression types.
internal static class PhysicalMemberCompletion
{
    internal sealed record Result(List<CompletionItem> Items, DependencySnapshot Reads, List<DefinitionCandidate> Declarations);
    internal static Result? Query(DocumentAnalysis host, int offset, WorkspaceFileProvider files, IncludeConfiguration configuration, CancellationToken cancellation)
    {
        var parse = host.Hlsl ?? host.EmbeddedHlsl.FirstOrDefault(e => e.Program.ContentSpan.Start <= offset && offset <= e.Program.ContentSpan.End)?.Parse;
        if (parse == null) { return null; }
        var tokens = parse.Lex.Tokens;
        var prefix = tokens.LastOrDefault(t => t.Kind == HlslTokenKind.Identifier && t.Span.Start < offset && offset <= t.Span.End);
        int before = prefix?.Span.Start ?? offset;
        int dot = -1;
        for (int i = 0; i < tokens.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (tokens[i].Text == "." && tokens[i].Span.End == before) { dot = i; break; }
        }
        if (dot < 1 || tokens[dot - 1].Kind != HlslTokenKind.Identifier || dot > 1 && tokens[dot - 2].Text is "." or "->" or "::") { return null; }
        string filter = prefix == null ? "" : prefix.Text.Substring(0, offset - prefix.Span.Start);
        var discovery = WrittenMacroParameter.Query(host, tokens[dot - 1].Span.Start, files, configuration, cancellation) ??
            ExploratoryDefinition.Query(host, tokens[dot - 1].Span.Start, files, configuration, cancellation);
        if (discovery.Status.Outcome is not ("PotentialMacroTailOrigin" or "ExploratoryPotentialMacroFunctionLocal" or "PotentialWrittenParameterOrigin")) { return null; }
        var types = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in discovery.Status.Candidates)
        {
            cancellation.ThrowIfCancellationRequested();
            if (candidate.Kind != "Parameter" && candidate.Kind != "Variable") { return null; }
            // Only simple explicit declarations: no arrays, modifiers, initializers or
            // inferred return values. Reject rather than guess a receiver type.
            string written = candidate.Signature;
            if (written == tokens[dot - 1].Text && candidate.Location.Uri == host.Document.Uri)
            {
                int declarationOffset = host.Source.GetOffset(new ShaderLab.Text.TextPosition(candidate.Location.Range.Start.Line, candidate.Location.Range.Start.Character));
                int declarationIndex = -1;
                for (int i = 1; i < tokens.Count; i++) { if (tokens[i].Span.Start == declarationOffset) { declarationIndex = i; break; } }
                if (declarationIndex <= 0 || tokens[declarationIndex - 1].Kind is not (HlslTokenKind.Identifier or HlslTokenKind.Keyword)) { return null; }
                written = tokens[declarationIndex - 1].Text + " " + written;
            }
            var words = written.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length != 2 || words[1] != tokens[dot - 1].Text || !words[0].All(c => char.IsLetterOrDigit(c) || c == '_')) { return null; }
            types.Add(words[0]);
        }
        if (types.Count == 0 || types.Count > 8) { return null; }
        int work = 0;
        var items = new Dictionary<string, CompletionItem>(StringComparer.Ordinal);
        var declarations = new List<DefinitionCandidate>();
        foreach (var source in discovery.Status.Sources)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!Uri.TryCreate(source.Uri, UriKind.Absolute, out var uri) || !uri.IsFile) { continue; }
            var file = discovery.Reads.Read(uri.LocalPath, cancellation);
            if (file == null || (work += file.Snapshot.Length) > 4 * 1024 * 1024) { return null; }
            HlslParseResult parsed;
            try { parsed = file.Uri == host.Document.Uri ? parse : HlslParser.Parse(file.Snapshot, cancellation); }
            catch (ArgumentException) { return null; }
            foreach (var structure in parsed.Root.Elements.OfType<HlslNode>().Where(n => n.Kind == HlslNodeKind.Struct))
            {
                cancellation.ThrowIfCancellationRequested();
                var name = structure.Elements.OfType<HlslToken>().Skip(1).FirstOrDefault();
                if (name == null || !types.Contains(name.Text)) { continue; }
                var structureTokens = structure.Elements.OfType<HlslToken>().ToArray();
                if (!structureTokens.Any(t => t.Text == "{" && !t.IsMissing) || !structureTokens.Any(t => t.Text == "}" && !t.IsMissing) ||
                    structureTokens.Any(t => t.IsMissing)) { continue; }
                foreach (var field in structure.Elements.OfType<HlslNode>().Where(n => n.Kind == HlslNodeKind.Declaration))
                {
                    // Unknown macro fields do not erase unrelated complete written
                    // fields. Such suggestions remain explicitly potential, not exhaustive.
                    if (parsed.Diagnostics.Any(d => field.Span.Contains(d.Span.Start))) { continue; }
                    if (field.Elements.Count < 2 || field.Elements[0] is not HlslNode type || type.Kind != HlslNodeKind.Type || field.Elements[1] is not HlslToken identifier || identifier.IsMissing || !identifier.Text.StartsWith(filter, StringComparison.Ordinal)) { continue; }
                    if (items.Count >= 256) { return null; }
                    string key = identifier.Text;
                    var location = new Location { Uri = file.Uri, Range = LspRange.From(file.Snapshot, identifier.Span) };
                    declarations.Add(new DefinitionCandidate { Kind = "Field", Location = location, Header = LspRange.From(file.Snapshot, field.Span), Signature = file.Snapshot.GetText(type.Span) + " " + key, BranchPath = identifier.BranchPath.ToList(), Owner = "Potential original written field" });
                    items.TryAdd(key, new CompletionItem { Label = key, Kind = 5, Detail = "Potential written field; variant not selected: " + file.Snapshot.GetText(type.Span) + " " + key });
                }
            }
        }
        return new Result(items.Values.ToList(), discovery.Reads, declarations);
    }
}
