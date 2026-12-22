using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis;

// Original explicit declarations only, not compiler-effective bindings.
internal static class WrittenValueNavigation
{
    internal static ExploratoryDefinitionResult? Query(DocumentAnalysis host, int offset, WorkspaceFileProvider files, IncludeConfiguration configuration, CancellationToken cancellation)
    {
        var parse = host.Hlsl ?? host.EmbeddedHlsl.FirstOrDefault(e => e.Program.ContentSpan.Contains(offset))?.Parse;
        if (parse == null) { return null; }
        int index = HlslTokenLookup.FindIndex(parse.Lex.Tokens, offset);
        if (index < 0 || parse.Lex.Tokens[index].Kind != HlslTokenKind.Identifier) { return null; }
        var use = parse.Lex.Tokens[index];
        if (index > 0 && parse.Lex.Tokens[index - 1].Text is "." or "->" or "::" || index + 1 < parse.Lex.Tokens.Count && parse.Lex.Tokens[index + 1].Text == "(") { return null; }
        var budget = new WorkBudget(100000, "Written value navigation budget exceeded.", cancellation, workspaceLimitException: true);
        void Tick() => budget.Tick();
        try
        {
            var view = MacroFunctionNavigation.Find(parse, offset, Tick);
            if (view == null) { return null; }
            var macro = parse.Lex.Tokens.FirstOrDefault(t => t.Text == view.Macro);
            if (macro == null) { return null; }
            var evidence = ExploratoryDefinition.Query(host, macro.Span.Start, files, configuration, cancellation);
            if (evidence.Status.Candidates.Count == 0 || evidence.Status.Candidates.Any(c => c.Kind != "Macro")) { return null; }
            foreach (var head in evidence.Status.Candidates)
            {
                Tick();
                if (!Uri.TryCreate(head.Location.Uri, UriKind.Absolute, out var uri) || !uri.IsFile) { return null; }
                var file = evidence.Reads.Read(uri.LocalPath, cancellation);
                if (file == null) { return null; }
                var lex = HlslLexer.Lex(file.Snapshot, cancellation);
                int start = file.Snapshot.GetOffset(new ShaderLab.Text.TextPosition(head.Header.Start.Line, head.Header.Start.Character));
                var directive = lex.Directives.FirstOrDefault(d => d.Token.Span.Start == start);
                if (directive == null || !MacroFunctionNavigation.CompatibleOrigin(lex.Source, directive, use.Text, cancellation, Tick, _ => Tick())) { return null; }
            }
            var candidates = new List<DefinitionCandidate>();
            void Add(HlslNode declaration, HlslToken name, ShaderLab.Text.TextSnapshot snapshot, string uri)
            {
                if (name.Text != use.Text || name.IsMissing || declaration.Elements[0] is not HlslNode type || type.Kind != HlslNodeKind.Type) { return; }
                var location = new Location { Uri = uri, Range = LspRange.From(snapshot, name.Span) };
                candidates.Add(new DefinitionCandidate { Kind = "Variable", Location = location, Header = LspRange.From(snapshot, declaration.Span), Signature = snapshot.GetText(type.Span) + " " + name.Text, BranchPath = name.BranchPath.ToList(), Owner = "Potential original written value" });
            }
            // Nearest containing block wins. Later same-scope declarations veto origins.
            var blocks = new List<HlslNode>(); var pending = new Stack<HlslNode>(); pending.Push(parse.Root);
            while (pending.Count > 0)
            {
                Tick(); var node = pending.Pop();
                if (node.Kind == HlslNodeKind.Block && node.Span.Contains(offset)) { blocks.Add(node); }
                foreach (var child in node.Elements.OfType<HlslNode>()) { pending.Push(child); }
            }
            foreach (var block in blocks.OrderBy(n => n.Span.Length))
            {
                foreach (var declaration in block.Elements.OfType<HlslNode>().Where(n => n.Kind == HlslNodeKind.Declaration))
                {
                    Tick(); var name = declaration.Elements.Skip(1).OfType<HlslToken>().FirstOrDefault();
                    if (name?.Text != use.Text) { continue; }
                    if (name.Span.Start >= offset || declaration.Elements.OfType<HlslToken>().Any(t => t.IsMissing) || parse.Diagnostics.Any(d => declaration.Span.Contains(d.Span.Start))) { return null; }
                    Add(declaration, name, host.Source, host.Document.Uri);
                }
                if (candidates.Count > 0) { break; }
            }
            if (candidates.Count == 0)
            {
                int units = 0;
                foreach (var source in evidence.Status.Sources)
                {
                    Tick(); if (!Uri.TryCreate(source.Uri, UriKind.Absolute, out var uri) || !uri.IsFile) { continue; }
                    var file = evidence.Reads.Read(uri.LocalPath, cancellation);
                    if (file == null || (units += file.Snapshot.Length) > 4 * 1024 * 1024) { return null; }
                    var root = file.Uri == host.Document.Uri ? parse : HlslParser.Parse(file.Snapshot, cancellation);
                    var bufferParse = root;
                    // Reparse only a physically delimited root buffer envelope. The
                    // lexer prefix must contain no brace, so a recovered function or
                    // struct body cannot be promoted to file scope.
                    int depth = 0;
                    foreach (var t in root.Lex.Tokens)
                    {
                        Tick(); if (t.Text == "{") depth++; else if (t.Text == "}") depth--;
                        if (depth != 0 || t.Text != "CBUFFER_START") continue;
                        bufferParse = HlslParser.Parse(HlslLexer.Lex(new HlslSource(file.Snapshot, new ShaderLab.Text.TextSpan(t.Span.Start, root.Lex.Source.ContentSpan.End - t.Span.Start)), cancellation), cancellation);
                        break;
                    }
                    PhysicalDeclarationNavigation.Find(parse, offset, Tick)?.ExtractBuffers(bufferParse, Tick, (_, _) => Tick(), (name, span, kind) =>
                    {
                        if (name.Text != use.Text) { return; }
                        var location = new Location { Uri = file.Uri, Range = LspRange.From(file.Snapshot, name.Span) };
                        candidates.Add(new DefinitionCandidate { Kind = "Variable", Location = location, Header = LspRange.From(file.Snapshot, span), Signature = file.Snapshot.GetText(span), BranchPath = name.BranchPath.ToList(), Owner = "Potential original buffer declaration" });
                    });
                    foreach (var declaration in bufferParse.Root.Elements.OfType<HlslNode>().Where(n => n.Kind == HlslNodeKind.Declaration))
                    {
                        Tick(); var name = declaration.Elements.Skip(1).OfType<HlslToken>().FirstOrDefault();
                        if (name == null || declaration.Elements.OfType<HlslToken>().Any(t => t.IsMissing) || root.Diagnostics.Any(d => declaration.Span.Contains(d.Span.Start))) { continue; }
                        Add(declaration, name, file.Snapshot, file.Uri);
                    }
                }
            }
            if (candidates.Count == 0) { return null; }
            evidence.Status.Candidates = candidates;
            evidence.Status.Locations = candidates.Select(c => c.Location).DistinctBy(l => (l.Uri, l.Range.Start.Line, l.Range.Start.Character)).ToList();
            evidence.Status.CandidateCount = evidence.Status.Locations.Count;
            evidence.Status.Outcome = "PotentialWrittenValueOrigin"; evidence.Status.PhysicalUse = use.Span;
            evidence.Status.Gaps.Add(new DefinitionGap { Kind = "UnexpandedBody", Reason = "Potential explicit written declaration only; unexpanded macros may shadow or alias this name. Not compiler-effective binding." });
            return evidence;
        }
        catch (WorkspaceResourceLimitException) { return null; }
        catch (ArgumentException) { return null; }
    }
}
