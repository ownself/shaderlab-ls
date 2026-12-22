using ShaderLab.Semantics;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using System.Text.RegularExpressions;

namespace ShaderLab.Corpus;

internal static class StructureAudit
{
    // No symbol spellings or source text are serialized by this audit.
    internal static object Analyze(HlslParseResult parse, CancellationToken cancellation, Action<string, int, int, string> finding)
    {
        var parents = new Dictionary<HlslNode, HlslNode>();
        var nodes = new List<HlslNode>();
        var stack = new Stack<HlslNode>(); stack.Push(parse.Root);
        while (stack.Count > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            var node = stack.Pop(); nodes.Add(node);
            foreach (var child in node.Elements.OfType<HlslNode>()) { parents[child] = node; stack.Push(child); }
        }
        var semantics = HlslBinder.Bind(parse, cancellation);
        var symbols = semantics.Symbols.GroupBy(s => s.Kind.ToString()).ToDictionary(g => g.Key, g => g.Count());
        int foreignCandidates = 0, localScopeEscapes = 0;
        foreach (var binding in semantics.Bindings)
        {
            cancellation.ThrowIfCancellationRequested();
            foreach (var candidate in binding.Candidates)
            {
                if (!semantics.Symbols.Contains(candidate)) { foreignCandidates++; finding("binding-foreign-region", binding.Span.Start, binding.Span.Length, "confirmed-consistency-failure"); }
                // Fields and global values can be reached through types/member lookup. Only local variables and parameters are checked here.
                if ((candidate.Kind == HlslSymbolKind.Parameter || candidate.Kind == HlslSymbolKind.Variable) && candidate.Scope.Parent != null && !candidate.Scope.Span.Contains(binding.Span.Start))
                { localScopeEscapes++; finding("binding-local-scope-escape", binding.Span.Start, binding.Span.Length, "needs-review"); }
            }
        }
        var unknowns = nodes.Where(n => n.Kind == HlslNodeKind.Unknown).Select(n =>
        {
            cancellation.ThrowIfCancellationRequested();
            var ancestors = new List<HlslNode>(); var cursor = n;
            while (parents.TryGetValue(cursor, out var parent)) { ancestors.Add(parent); cursor = parent; }
            string text = parse.Lex.Source.Document.GetText(n.Span);
            string shape = Regex.Replace(Regex.Replace(text, @"[A-Za-z_]\w*", "ID"), @"\s+", " ").Trim();
            // Exact original numbers/strings are never emitted.
            string form = shape switch { "ID" => "word", "(ID)" or "( ID )" => "one-argument-group", "(ID, ID)" or "(ID,ID)" => "two-argument-group", "" => "empty", _ => "other" };
            var first = parse.Lex.Tokens.FirstOrDefault(t => t.Span.Start >= n.Span.Start && t.Span.Start < n.Span.End);
            bool upper = first != null && first.Kind == HlslTokenKind.Identifier && first.Text.Any(char.IsLetter) && first.Text.All(c => !char.IsLetter(c) || char.IsUpper(c));
            return new { start = n.Span.Start, length = n.Span.Length, parent = ancestors.FirstOrDefault()?.Kind.ToString(), inFunction = ancestors.Any(a => a.Kind == HlslNodeKind.Function), form, uppercaseFirstWord = upper };
        }).OrderBy(n => n.start).ToArray();
        var functions = nodes.Where(n => n.Kind == HlslNodeKind.Function).OrderBy(n => n.Span.Start).Select(n =>
        {
            var body = n.Elements.OfType<HlslNode>().FirstOrDefault(c => c.Kind == HlslNodeKind.Block);
            var ownSymbols = semantics.Symbols.Where(s => s.Kind == HlslSymbolKind.Function && n.Elements.OfType<HlslToken>().Any(t => t.Span.Start == s.Declaration.Start)).ToArray();
            var bindings = semantics.Bindings.Where(b => body != null && body.Span.Contains(b.Span.Start)).ToArray();
            return new { start = n.Span.Start, length = n.Span.Length, nameStart = ownSymbols.FirstOrDefault()?.Declaration.Start, bodyStart = body?.Span.Start, symbolCount = ownSymbols.Length, parameterNodes = n.Elements.OfType<HlslNode>().Count(c => c.Kind == HlslNodeKind.Parameter), namedParameterNodes = n.Elements.OfType<HlslNode>().Where(c => c.Kind == HlslNodeKind.Parameter).Count(c => c.Elements.OfType<HlslToken>().Any(t => !t.IsMissing && t.Kind == HlslTokenKind.Identifier)), parameterSymbols = semantics.Symbols.Count(s => s.Kind == HlslSymbolKind.Parameter && s.Scope.Span.Start == n.Span.Start && s.Scope.Span.End == n.Span.End), bindings = bindings.Length, resolvedBindings = bindings.Count(b => b.Candidates.Count > 0), completeSignature = ownSymbols.Length == 1 && ownSymbols[0].FunctionSignature?.IsComplete == true };
        }).ToArray();
        var orphanBlocks = nodes.Where(n => n.Kind == HlslNodeKind.Block && parents.TryGetValue(n, out var p) && p.Kind == HlslNodeKind.CompilationUnit).Select(n => new { start = n.Span.Start, length = n.Span.Length, bindings = semantics.Bindings.Count(b => n.Span.Contains(b.Span.Start)) }).OrderBy(n => n.start).ToArray();
        return new { regionStart = parse.Lex.Source.ContentSpan.Start, regionLength = parse.Lex.Source.ContentSpan.Length, orphanBlocks, symbols, bindingTargets = semantics.Bindings.Select(b => new { start = b.Span.Start, length = b.Span.Length, targets = b.Candidates.Select(s => new { start = s.Declaration.Start, length = s.Declaration.Length, kind = s.Kind.ToString() }).ToArray() }).ToArray(), bindings = semantics.Bindings.Count, resolvedBindings = semantics.Bindings.Count(b => b.Candidates.Count > 0), foreignCandidates, localScopeEscapes, functions, unknowns };
    }
}
