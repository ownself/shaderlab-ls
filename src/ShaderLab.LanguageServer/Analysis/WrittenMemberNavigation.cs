using System;
using System.Linq;
using System.Threading;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis;

internal static class WrittenMemberNavigation
{
    internal static ExploratoryDefinitionResult? Query(DocumentAnalysis host, int offset, WorkspaceFileProvider files, IncludeConfiguration configuration, CancellationToken cancellation)
    {
        var parse = host.Hlsl ?? host.EmbeddedHlsl.FirstOrDefault(e => e.Program.ContentSpan.Contains(offset))?.Parse;
        if (parse == null) { return null; }
        var tokens = parse.Lex.Tokens;
        int index = -1;
        for (int i = 0; i < tokens.Count; i++) { cancellation.ThrowIfCancellationRequested(); if (tokens[i].Span.Contains(offset)) { index = i; break; } }
        if (index < 2 || tokens[index].Kind != HlslTokenKind.Identifier || tokens[index - 1].Text != ".") { return null; }
        bool swizzle = false; int member = index;
        if (index >= 4 && tokens[index - 3].Text == ".")
        {
            swizzle = true; member = index - 2;
        }
        if (member < 2 || tokens[member - 2].Kind != HlslTokenKind.Identifier || member > 2 && tokens[member - 3].Text is "." or "->" or "::") { return null; }
        var result = PhysicalMemberCompletion.Query(host, tokens[member - 1].Span.End, files, configuration, cancellation);
        if (result == null) { return null; }
        var candidates = result.Declarations.Where(c => c.Signature.Split(' ').Last() == tokens[member].Text).ToList();
        if (swizzle)
        {
            string selection = tokens[index].Text;
            foreach (var candidate in candidates)
            {
                string type = candidate.Signature.Split(' ')[0];
                int width = type.Length > 1 && type[^1] >= '2' && type[^1] <= '4' &&
                    new[] { "float", "half", "double", "int", "uint", "bool" }.Contains(type[..^1], StringComparer.Ordinal) ? type[^1] - '0' : 0;
                if (width == 0 || selection.Length == 0 || selection.Length > 4 ||
                    !(selection.All(c => "xyzw".IndexOf(c) is int p && p >= 0 && p < width) || selection.All(c => "rgba".IndexOf(c) is int p && p >= 0 && p < width))) { return null; }
            }
        }
        if (candidates.Count == 0) { return null; }
        var status = new DefinitionStatus { Outcome = "PotentialWrittenFieldOrigin", PhysicalUse = tokens[index].Span, Candidates = candidates,
            Locations = candidates.Select(c => c.Location).DistinctBy(l => (l.Uri, l.Range.Start.Line, l.Range.Start.Character)).ToList() };
        status.CandidateCount = status.Locations.Count;
        status.Gaps.Add(new DefinitionGap { Kind = "WrittenReceiverType", Reason = swizzle ? "Vector selection origin is the written field, not a declaration of the swizzle. Variant and macro effects not certified." : "Potential original field of the explicit written receiver type; macro effects and variants not certified." });
        return new ExploratoryDefinitionResult(status, result.Reads);
    }
}
