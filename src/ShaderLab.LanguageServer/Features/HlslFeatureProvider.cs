using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.LanguageServer.Features
{
    public static class HlslFeatureProvider
    {
        private static readonly string[] CompletionKeywords = new[] { "float", "float2", "float3", "float4", "int", "uint", "bool", "struct", "cbuffer", "return", "if", "else", "for", "while", "discard" };
        public static HlslSemanticResult? Entry(DocumentAnalysis analysis, int offset)
        {
            if (analysis.HlslSemantics != null) { return analysis.HlslSemantics; }
            foreach (EmbeddedHlslAnalysis embedded in analysis.EmbeddedHlsl)
            {
                if (offset >= embedded.Program.ContentSpan.Start && (offset < embedded.Program.ContentSpan.End ||
                    !embedded.Program.IsTerminated && offset == embedded.Program.ContentSpan.End)) { return embedded.Semantics; }
            }
            return null;
        }
        private static HlslToken? TokenAt(HlslSemanticResult entry, int offset) =>
            HlslTokenLookup.FindToken(entry.Parse.Lex.Tokens, offset);
        private static List<HlslSymbol> Candidates(HlslSemanticResult entry, HlslToken token)
        {
            HlslBinding? binding = entry.Bindings.FirstOrDefault(b => b.Span.Equals(token.Span));
            if (binding != null) { return binding.Candidates.ToList(); }
            return entry.Symbols.Where(s => s.Declaration.Equals(token.Span)).ToList();
        }
        private static RoutedHlslEntry? RoutedEntry(DocumentAnalysis analysis, int offset)
        { return analysis.RoutedEntries.SingleOrDefault(e => e.Span.Start <= offset && offset <= e.Span.End); }
        private static DocumentAnalysis? QueryCompatibility(DocumentAnalysis analysis, int offset, CancellationToken cancellation)
        {
            var route = RoutedEntry(analysis, offset);
            if (route == null) { return null; }
            if (route.Analysis.MissingMemberCompletion != null || route.Analysis.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.Unsupported)
            {
                var recoveryViews = route.Compatibility(cancellation, HlslCompatibilityReason.UnsupportedAnalysis);
                return recoveryViews.Count == 0 ? null : analysis.CompatibilityView(recoveryViews, route.Span);
            }
            if (route.Analysis.Status != ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted) { return null; }
            var query = GuardedLookup.Query(route.Analysis, route.Conditions, analysis.Document.Uri, offset, cancellation);
            // UnknownContext is terminal: compatibility must not discard an unknown alternative.
            if (query.Status != GuardedQueryStatus.UnsupportedContext) { return null; }
            var views = route.Compatibility(cancellation, HlslCompatibilityReason.UnsupportedQuery);
            return views.Count == 0 ? null : analysis.CompatibilityView(views, route.Span);
        }
        private static IReadOnlyList<GuardedLookupCandidate> GuardedCandidates(DocumentAnalysis analysis, int offset, CancellationToken cancellation)
        {
            var query = GuardedLookup.Query(analysis.Guarded!, analysis.GuardedConditions!, analysis.Document.Uri, offset, cancellation);
            if (query.Status == GuardedQueryStatus.BudgetExceeded) { throw new GuardedQueryBudgetException(query.Limitation ?? "Guarded query budget exceeded."); }
            return query.Candidates;
        }
        private static DocumentAnalysis? GuardedEntryView(DocumentAnalysis analysis, int offset, CancellationToken cancellation)
        {
            var entries = analysis.GuardedEntries.Where(e => e.Entry.Start <= offset && offset < e.Entry.End).ToList();
            if (entries.Count != 1) { return null; }
            cancellation.ThrowIfCancellationRequested();
            var view = analysis.GuardedView(entries[0].Analysis, entries[0].Conditions);
            return view;
        }
        // Shared source is queried independently in each actual consumer entry.
        // Never union partial answers when any consumer cannot answer the query.
        private static List<DocumentAnalysis>? SharedViews(DocumentAnalysis analysis, int offset, CancellationToken cancellation, bool completion = false)
        {
            if (RoutedEntry(analysis, offset) != null) { return null; }
            var routes = analysis.RoutedEntries.Where(e => e.ContainsSourceOffset(offset)).ToList();
            if (routes.Count == 0) { return null; }
            if (routes.Count > 32) { throw new GuardedQueryBudgetException("Shared source consumer query budget exceeded."); }
            var views = new List<DocumentAnalysis>();
            foreach (var route in routes)
            {
                cancellation.ThrowIfCancellationRequested();
                if (route.Analysis.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.BudgetExceeded)
                { throw new GuardedQueryBudgetException("Shared consumer analysis budget exceeded."); }
                if (route.Analysis.Status != ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted) { return new List<DocumentAnalysis>(); }
                GuardedQueryResult query;
                if (completion)
                {
                    var tokens = Entry(analysis, offset)?.Parse.Lex.Tokens;
                    var prefixToken = tokens?.LastOrDefault(t => t.Kind == HlslTokenKind.Identifier && t.Span.Start < offset && offset <= t.Span.End);
                    string prefix = prefixToken == null ? "" : prefixToken.Text.Substring(0, offset - prefixToken.Span.Start);
                    bool member = tokens?.LastOrDefault(t => t.Kind != HlslTokenKind.EndOfFile && t.Span.End <= (prefixToken?.Span.Start ?? offset))?.Text == ".";
                    query = member ? GuardedLookup.CompleteMembers(route.Analysis, route.Conditions, analysis.Document.Uri, offset, prefix, cancellation)
                        : GuardedLookup.QueryNames(route.Analysis, route.Conditions, analysis.Document.Uri, offset, prefix, cancellation);
                }
                else { query = GuardedLookup.Query(route.Analysis, route.Conditions, analysis.Document.Uri, offset, cancellation); }
                if (query.Status == GuardedQueryStatus.BudgetExceeded) { throw new GuardedQueryBudgetException(query.Limitation ?? "Shared entry query budget exceeded."); }
                if (query.Status == GuardedQueryStatus.UnsupportedContext || query.Status == GuardedQueryStatus.UnknownContext) { return new List<DocumentAnalysis>(); }
                views.Add(analysis.GuardedView(route.Analysis, route.Conditions));
            }
            return views;
        }
        public static List<Location> Definitions(DocumentAnalysis analysis, int offset, CancellationToken cancellation = default)
        {
            var result = DefinitionsCore(analysis, offset, cancellation);
            var written = Entry(analysis, offset);
            // Original-source negative proof only when no macro/include can change
            // the physical call's argument count. External candidates stay untouched.
            if (written == null || written.Parse.Lex.Directives.Any(d => d.Name is "define" or "include" or "include_with_pragmas")) return result;
            return result.Where(location =>
            {
                if (location.Uri != analysis.Document.Uri) return true;
                int start = analysis.Source.GetOffset(new ShaderLab.Text.TextPosition(location.Range.Start.Line, location.Range.Start.Character));
                var symbol = written.Symbols.FirstOrDefault(s => s.Declaration.Start == start);
                return symbol == null || DefinitionArity.Keep(written, offset, symbol, cancellation);
            }).ToList();
        }
        private static List<Location> DefinitionsCore(DocumentAnalysis analysis, int offset, CancellationToken cancellation)
        {
            var physicalRoute = RoutedEntry(analysis, offset);
            if (physicalRoute != null)
            {
                var navigation = DefinitionNavigation.Query(physicalRoute, analysis.Document.Uri, offset, cancellation);
                if (navigation.Status == DefinitionNavigationStatus.PartialKnown) { return navigation.Locations; }
                if (navigation.Status == DefinitionNavigationStatus.BudgetExceeded) { return new List<Location>(); }
            }
            var shared = SharedViews(analysis, offset, cancellation);
            if (shared != null)
            {
                var locations = new List<Location>();
                foreach (var view in shared) { locations.AddRange(Definitions(view, offset, cancellation)); }
                return locations.DistinctBy(l => (l.Uri, l.Range.Start.Line, l.Range.Start.Character, l.Range.End.Line, l.Range.End.Character)).ToList();
            }
            var compatibility = QueryCompatibility(analysis, offset, cancellation);
            if (compatibility != null) { return Definitions(compatibility, offset, cancellation); }
            var guardedView = GuardedEntryView(analysis, offset, cancellation);
            if (guardedView != null) { return Definitions(guardedView, offset, cancellation); }
            List<Location> result = new List<Location>();
            if (analysis.Guarded != null && analysis.GuardedConditions != null)
            {
                foreach (var candidate in GuardedCandidates(analysis, offset, cancellation))
                {
                    var original = candidate.Composition.Original(candidate.Symbol.Declaration);
                    if (original.HasValue) { var value = original.Value; result.Add(new Location { Uri = value.Uri, Range = LspRange.From(value.Source, value.Span) }); }
                }
                return result.DistinctBy(l => (l.Uri, l.Range.Start.Line, l.Range.Start.Character, l.Range.End.Line, l.Range.End.Character)).ToList();
            }
            var composed = analysis.Composed.Where(c => c.Entry.Start <= offset && offset <= c.Entry.End).ToList();
            if (composed.Count != 0)
            {
                foreach (var candidate in composed)
                {
                    foreach (int mapped in candidate.Analysis.Offsets(analysis.Document.Uri, offset))
                    {
                        HlslToken? use = TokenAt(candidate.Analysis.Semantics, mapped);
                        if (use == null) { continue; }
                        foreach (var symbol in Candidates(candidate.Analysis.Semantics, use))
                        {
                            var original = candidate.Analysis.Original(symbol.Declaration);
                            if (original.HasValue) { var value = original.Value; result.Add(new Location { Uri = value.Uri, Range = LspRange.From(value.Source, value.Span) }); }
                        }
                    }
                }
                return result.DistinctBy(l => (l.Uri, l.Range.Start.Line, l.Range.Start.Character, l.Range.End.Line, l.Range.End.Character)).ToList();
            }
            HlslSemanticResult? entry = Entry(analysis, offset);
            HlslToken? token = entry == null ? null : TokenAt(entry, offset);
            if (token == null || entry == null || token.Kind != HlslTokenKind.Identifier) { return result; }
            foreach (HlslSymbol symbol in Candidates(entry, token).DistinctBy(s => s.Id))
            { result.Add(new Location { Uri = analysis.Document.Uri, Range = LspRange.From(analysis.Source, symbol.Declaration) }); }
            return result;
        }
        public static HoverResult? Hover(DocumentAnalysis analysis, int offset, CancellationToken cancellation = default)
        {
            var result = HoverCore(analysis, offset, cancellation);
            if (result == null) { return null; }
            // Guarded/composed views carry synthetic coordinates. Hover highlights
            // the queried written token, not a declaration or composed zero range.
            var physical = Entry(analysis, offset);
            var written = physical == null ? null : TokenAt(physical, offset);
            if (written != null && !written.IsMissing && written.Kind is HlslTokenKind.Identifier or HlslTokenKind.Keyword)
            { result.Range = LspRange.From(analysis.Source, written.Span); }
            return result;
        }
        private static HoverResult? HoverCore(DocumentAnalysis analysis, int offset, CancellationToken cancellation)
        {
            var shared = SharedViews(analysis, offset, cancellation);
            if (shared != null)
            {
                var descriptions = new List<string>();
                foreach (var view in shared)
                {
                    var hover = Hover(view, offset, cancellation);
                    if (hover != null) { descriptions.Add(hover.Contents.Value); }
                }
                return descriptions.Count == 0 ? null : MarkdownHover(string.Join("\n\n", descriptions.Distinct()) + "\n\nShared source: candidates from consuming Program entries; entry not selected.");
            }
            var route = RoutedEntry(analysis, offset);
            if (route != null && route.Analysis.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted)
            {
                var builtinDescriptions = new HashSet<string>(StringComparer.Ordinal);
                bool completeBuiltinCoverage = true;
                foreach (var region in route.Analysis.Regions)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var invocation = region.Composition.Map.Where(m => m.Origin.Origins.Any(o => o.Call.Uri == analysis.Document.Uri && o.Call.Span.Start <= offset && offset < o.Call.Span.End)).ToList();
                    // Only single-token builtin aliases qualify. A whole declaration or
                    // any non-builtin alternative must follow typed semantic routing.
                    if (invocation.Count != 0 && (invocation.Count != 1 || BuiltinTypeDescription(invocation[0].Origin.Text) == null)) { completeBuiltinCoverage = false; }
                    var positions = region.Composition.Offsets(analysis.Document.Uri, offset).Concat(invocation.Count == 1 ? invocation.Select(m => m.Span.Start) : Array.Empty<int>()).Distinct();
                    foreach (int mapped in positions)
                    {
                        var typeToken = TokenAt(region.Composition.Semantics, mapped);
                        if (typeToken?.Kind != HlslTokenKind.Keyword) { continue; }
                        string? description = BuiltinTypeDescription(typeToken.Text);
                        if (description != null) { builtinDescriptions.Add(description); }
                    }
                }
                if (completeBuiltinCoverage && builtinDescriptions.Count != 0)
                { return MarkdownHover(string.Join("\n\n", builtinDescriptions) + (builtinDescriptions.Count > 1 ? "\n\nConditional type alternatives; variant not selected." : "")); }
            }
            var compatibility = QueryCompatibility(analysis, offset, cancellation);
            if (compatibility != null) { return Hover(compatibility, offset, cancellation); }
            var guardedView = GuardedEntryView(analysis, offset, cancellation);
            if (guardedView != null) { return Hover(guardedView, offset, cancellation); }
            if (analysis.Guarded != null && analysis.GuardedConditions != null)
            {
                var candidates = GuardedCandidates(analysis, offset, cancellation);
                var descriptions = candidates.Select(c => c.Symbol.Signature ?? c.Symbol.Kind + " " + c.Symbol.Type.Name + " " + c.Symbol.Name).Distinct().ToList();
                bool isCode = descriptions.Count != 0;
                if (!isCode)
                {
                    foreach (var region in analysis.Guarded.Regions)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        foreach (int mapped in region.Composition.Offsets(analysis.Document.Uri, offset))
                        {
                            var typeToken = TokenAt(region.Composition.Semantics, mapped);
                            if (typeToken == null || typeToken.Kind != HlslTokenKind.Keyword) { continue; }
                            string? builtin = BuiltinTypeDescription(typeToken.Text);
                            if (builtin != null) { descriptions.Add(builtin); }
                        }
                    }
                }
                if (descriptions.Count == 0) { return null; }
                return isCode
                    ? MarkdownHover(FormatHlslCode(descriptions.Distinct(), "Conditional declaration analysis; variant not selected."))
                    : MarkdownHover(string.Join("\n\n", descriptions.Distinct()) + "\n\nConditional declaration analysis; variant not selected.");
            }
            var views = analysis.Composed.Where(c => c.Entry.Start <= offset && offset <= c.Entry.End).ToList();
            if (views.Count != 0)
            {
                List<string> descriptions = new List<string>();
                foreach (var view in views)
                {
                    foreach (int mapped in view.Analysis.Offsets(analysis.Document.Uri, offset))
                    {
                        var hover = Hover(view.Analysis.FeatureDocument, mapped);
                        if (hover != null) { descriptions.Add(hover.Contents.Value); }
                    }
                }
                return descriptions.Count == 0 ? null : MarkdownHover(string.Join("\n\n", descriptions.Distinct()) + (views.Count > 1 ? "\n\nConditional candidates; variant not selected." : ""));
            }
            HlslSemanticResult? entry = Entry(analysis, offset);
            HlslToken? token = entry == null ? null : TokenAt(entry, offset);
            if (token == null || entry == null || (token.Kind != HlslTokenKind.Identifier && token.Kind != HlslTokenKind.Keyword)) { return null; }
            List<HlslSymbol> symbols = Candidates(entry, token);
            if (symbols.Count == 0)
            {
                string? description = BuiltinTypeDescription(token.Text);
                if (description == null) { return null; }
                return MarkdownHover(description, LspRange.From(analysis.Source, token.Span));
            }
            return MarkdownHover(
                FormatHlslCode(symbols.Select(s => s.Signature ?? (s.Kind + " " + s.Type.Name + " " + s.Name)),
                    symbols.Count > 1 ? "Multiple candidates; overload/conditional selection is not performed." : null),
                LspRange.From(analysis.Source, token.Span));
        }
        private static HoverResult MarkdownHover(string value, LspRange? range = null)
        {
            var hover = new HoverResult { Contents = new MarkupContent { Kind = "markdown", Value = value } };
            if (range != null) { hover.Range = range; }
            return hover;
        }
        private static string FormatHlslCode(IEnumerable<string> signatures, string? note = null)
        {
            string body = "```hlsl\n" + string.Join("\n", signatures) + "\n```";
            return string.IsNullOrEmpty(note) ? body : body + "\n\n" + note;
        }
        private static string? BuiltinTypeDescription(string name)
        {
            if (name == "void") { return "void — HLSL type with no return value."; }
            foreach (string scalar in new[] { "bool", "int", "uint", "half", "float", "double" })
            {
                if (!name.StartsWith(scalar, StringComparison.Ordinal)) { continue; }
                string suffix = name.Substring(scalar.Length);
                string shape;
                if (suffix.Length == 0) { shape = "scalar"; }
                else if (suffix.Length == 1 && IsDimension(suffix[0])) { shape = suffix + "-component vector"; }
                else if (suffix.Length == 3 && IsDimension(suffix[0]) && suffix[1] == 'x' && IsDimension(suffix[2]))
                { shape = suffix[0] + "-row, " + suffix[2] + "-column matrix"; }
                else { continue; }
                string element = scalar == "bool" ? "Boolean" : scalar == "int" ? "signed integer" : scalar == "uint" ? "unsigned integer" :
                    scalar == "double" ? "double-precision floating-point" : scalar == "half" ? "half-precision floating-point (effective precision depends on target)" : "single-precision floating-point";
                return name + " — HLSL " + shape + " of " + element + " values.";
            }
            return null;
        }
        private static bool IsDimension(char value) { return value >= '1' && value <= '4'; }

        private static List<CompletionItem>? MissingMemberItems(DocumentAnalysis analysis, int offset, CancellationToken cancellation)
        {
            var owner = RoutedEntry(analysis, offset);
            var routes = owner != null ? new List<RoutedHlslEntry> { owner } : analysis.RoutedEntries.Where(e => e.ContainsSourceOffset(offset)).ToList();
            if (offset <= 0 || analysis.Source.Text[offset - 1] != '.' || !routes.Any(e => e.Analysis.MissingMemberCompletion != null)) { return null; }
            bool ownsSite = false; int ownershipWork = 0;
            foreach (var route in routes)
            {
                cancellation.ThrowIfCancellationRequested();
                if (++ownershipWork > 100000) { throw new GuardedQueryBudgetException("Missing member site ownership budget exceeded."); }
                var data = route.Analysis.MissingMemberCompletion;
                if (data == null) { continue; }
                var dot = (HlslToken)data.Site.Elements[1];
                foreach (var mapped in data.Composition.Map)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (++ownershipWork > 100000) { throw new GuardedQueryBudgetException("Missing member site ownership budget exceeded."); }
                    if (mapped.Span.Equals(dot.Span) && mapped.Origin.Uri == analysis.Document.Uri && mapped.Origin.Span.End == offset && mapped.Origin.Span.Length == 1)
                    { ownsSite = true; break; }
                }
            }
            if (!ownsSite) { return null; }
            if (routes.Count > 32) { throw new GuardedQueryBudgetException("Missing member consumer budget exceeded."); }
            var candidates = new List<GuardedLookupCandidate>();
            foreach (var route in routes)
            {
                cancellation.ThrowIfCancellationRequested();
                if (route.Analysis.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.BudgetExceeded) { throw new GuardedQueryBudgetException("Missing member consumer analysis budget exceeded."); }
                var data = route.Analysis.MissingMemberCompletion;
                if (data == null) { return new List<CompletionItem>(); }
                var query = GuardedLookup.CompleteMissingMember(data, route.Conditions, analysis.Document.Uri, offset, cancellation);
                if (query.Status == GuardedQueryStatus.BudgetExceeded) { throw new GuardedQueryBudgetException(query.Limitation ?? "Missing member query budget exceeded."); }
                if (query.Status == GuardedQueryStatus.UnsupportedContext) { return new List<CompletionItem>(); }
                candidates.AddRange(query.Candidates);
            }
            return candidates.GroupBy(c => c.Symbol.Name).Select(group => new CompletionItem { Label = group.Key, Kind = 5, Detail = string.Join(" | ", group.Select(c => c.Symbol.Type.Name).Distinct()) }).ToList();
        }
        private static bool CompletionSuppressed(HlslSemanticResult? entry, int offset)
        {
            return entry != null && entry.Parse.Lex.Tokens.Any(t =>
                ((t.Kind == HlslTokenKind.Directive || t.Kind == HlslTokenKind.String || t.Kind == HlslTokenKind.Character) && t.Span.Start <= offset && offset <= t.Span.End)
                || t.LeadingTrivia.Any(trivia => (trivia.Kind == HlslTriviaKind.LineComment || trivia.Kind == HlslTriviaKind.BlockComment) && trivia.Span.Start <= offset && offset < trivia.Span.End));
        }
        public static List<CompletionItem> Completion(DocumentAnalysis analysis, int offset, CancellationToken cancellation = default)
            => CompletionWithStatus(analysis, offset, cancellation).Items;

        public static CompletionList CompletionWithStatus(DocumentAnalysis analysis, int offset, CancellationToken cancellation = default)
        {
            if (CompletionSuppressed(Entry(analysis, offset), offset)) { return new CompletionList(); }
            var recovered = MissingMemberItems(analysis, offset, cancellation);
            if (recovered != null) { return new CompletionList { Items = recovered }; }
            var shared = SharedViews(analysis, offset, cancellation, completion: true);
            if (shared != null)
            {
                var sharedItems = new List<CompletionItem>();
                bool incomplete = false;
                foreach (var view in shared)
                {
                    var part = CompletionWithStatus(view, offset, cancellation);
                    incomplete |= part.IsIncomplete;
                    sharedItems.AddRange(part.Items);
                }
                var merged = sharedItems.GroupBy(i => (i.Label, i.Kind)).Select(group => new CompletionItem { Label = group.Key.Label, Kind = group.Key.Kind,
                    Detail = string.Join(" | ", group.Select(i => i.Detail).Distinct()) }).ToList();
                return new CompletionList { IsIncomplete = incomplete, Items = merged };
            }
            var route = RoutedEntry(analysis, offset);
            if (route != null && (route.Analysis.MissingMemberCompletion != null || route.Analysis.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.Unsupported))
            {
                var recoveryViews = route.Compatibility(cancellation, HlslCompatibilityReason.UnsupportedAnalysis);
                if (recoveryViews.Count != 0) { return CompletionWithStatus(analysis.CompatibilityView(recoveryViews, route.Span), offset, cancellation); }
            }
            if (route != null && route.Analysis.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted)
            {
                var lexical = Entry(analysis, offset);
                var routeTokens = lexical?.Parse.Lex.Tokens;
                var routePrefixToken = routeTokens?.LastOrDefault(t => t.Kind == HlslTokenKind.Identifier && t.Span.Start < offset && offset <= t.Span.End);
                string routePrefix = routePrefixToken == null ? "" : routePrefixToken.Text.Substring(0, offset - routePrefixToken.Span.Start);
                bool member = routeTokens?.LastOrDefault(t => t.Kind != HlslTokenKind.EndOfFile && t.Span.End <= (routePrefixToken?.Span.Start ?? offset))?.Text == ".";
                var query = member ? GuardedLookup.CompleteMembers(route.Analysis, route.Conditions, analysis.Document.Uri, offset, routePrefix, cancellation)
                    : GuardedLookup.QueryNames(route.Analysis, route.Conditions, analysis.Document.Uri, offset, routePrefix, cancellation);
                if (query.Status == GuardedQueryStatus.BudgetExceeded) { throw new GuardedQueryBudgetException(query.Limitation ?? "Guarded completion budget exceeded."); }
                if (query.Status == GuardedQueryStatus.UnknownContext) { return new CompletionList(); }
                if (query.Status == GuardedQueryStatus.NoBinding)
                {
                    if (member) { return new CompletionList(); }
                    var keywordOnly = new List<CompletionItem>();
                    foreach (string keyword in CompletionKeywords)
                    { if (keyword.StartsWith(routePrefix, StringComparison.Ordinal)) { keywordOnly.Add(new CompletionItem { Label = keyword, Kind = 14, Detail = "HLSL keyword/type" }); } }
                    return new CompletionList { Items = keywordOnly };
                }
                if (query.Status == GuardedQueryStatus.Resolved)
                {
                    if (member)
                    {
                        var memberItems = query.Candidates.GroupBy(c => c.Symbol.Name).Select(group => new CompletionItem { Label = group.Key,
                            Kind = group.First().Symbol.Kind == HlslSymbolKind.Function ? 2 : 5,
                            Detail = string.Join(" | ", group.Select(c => c.Symbol.Kind == HlslSymbolKind.Function ? (c.Symbol.Signature ?? c.Symbol.Type.Name) : c.Symbol.Type.Name).Distinct()) }).ToList();
                        return new CompletionList { IsIncomplete = query.Truncated, Items = memberItems };
                    }
                    var nameItems = query.Candidates.GroupBy(s => s.Symbol.Name).Select(group => new CompletionItem { Label = group.Key,
                        Kind = group.First().Symbol.Kind == HlslSymbolKind.Function ? 3 : 6,
                        Detail = string.Join(" | ", group.Select(s => s.Symbol.Signature ?? s.Symbol.Type.Name + " " + s.Symbol.Name).Distinct()) }).ToList();
                    foreach (string keyword in CompletionKeywords)
                    { if (keyword.StartsWith(routePrefix, StringComparison.Ordinal)) { nameItems.Add(new CompletionItem { Label = keyword, Kind = 14, Detail = "HLSL keyword/type" }); } }
                    return new CompletionList { IsIncomplete = query.Truncated, Items = nameItems };
                }
                if (query.Status == GuardedQueryStatus.UnsupportedContext)
                {
                    var routeViews = route.Compatibility(cancellation, HlslCompatibilityReason.UnsupportedQuery);
                    if (routeViews.Count != 0) { return CompletionWithStatus(analysis.CompatibilityView(routeViews, route.Span), offset, cancellation); }
                }
            }
            var guardedView = GuardedEntryView(analysis, offset, cancellation);
            if (guardedView != null) { return CompletionWithStatus(guardedView, offset, cancellation); }
            var originalEntry = Entry(analysis, offset);
            if (analysis.Guarded != null && analysis.GuardedConditions != null && originalEntry != null)
            {
                var sourceTokens = originalEntry.Parse.Lex.Tokens;
                var guardedPrefixToken = sourceTokens.LastOrDefault(t => t.Kind == HlslTokenKind.Identifier && t.Span.Start < offset && offset <= t.Span.End);
                string guardedPrefix = guardedPrefixToken == null ? "" : guardedPrefixToken.Text.Substring(0, offset - guardedPrefixToken.Span.Start);
                int guardedBefore = guardedPrefixToken?.Span.Start ?? offset;
                if (sourceTokens.LastOrDefault(t => t.Kind != HlslTokenKind.EndOfFile && t.Span.End <= guardedBefore)?.Text == ".")
                {
                    var members = GuardedLookup.CompleteMembers(analysis.Guarded, analysis.GuardedConditions, analysis.Document.Uri, offset, guardedPrefix, cancellation);
                    if (members.Status == GuardedQueryStatus.BudgetExceeded) { throw new GuardedQueryBudgetException(members.Limitation ?? "Guarded member completion budget exceeded."); }
                    return new CompletionList { IsIncomplete = members.Truncated, Items = members.Candidates.GroupBy(c => c.Symbol.Name).Select(group => new CompletionItem { Label = group.Key,
                        Kind = group.First().Symbol.Kind == HlslSymbolKind.Function ? 2 : 5,
                        Detail = string.Join(" | ", group.Select(c => c.Symbol.Kind == HlslSymbolKind.Function ? (c.Symbol.Signature ?? c.Symbol.Type.Name) : c.Symbol.Type.Name).Distinct()) }).ToList() };
                }
                var symbols = GuardedLookup.CompleteNamesCore(analysis.Guarded, analysis.GuardedConditions, analysis.Document.Uri, offset, guardedPrefix, out bool truncated, cancellation);
                var guardedItems = symbols.GroupBy(s => s.Symbol.Name).Select(group => new CompletionItem { Label = group.Key,
                    Kind = group.First().Symbol.Kind == HlslSymbolKind.Function ? 3 : 6,
                    Detail = string.Join(" | ", group.Select(s => s.Symbol.Signature ?? s.Symbol.Type.Name + " " + s.Symbol.Name).Distinct()) }).ToList();
                bool mappedCursor = analysis.Guarded.Regions.Any(r => r.Composition.Offsets(analysis.Document.Uri, offset, cursor: true).Any());
                foreach (string keyword in mappedCursor ? CompletionKeywords : Array.Empty<string>())
                { if (keyword.StartsWith(guardedPrefix, StringComparison.Ordinal)) { guardedItems.Add(new CompletionItem { Label = keyword, Kind = 14, Detail = "HLSL keyword/type" }); } }
                return new CompletionList { IsIncomplete = truncated, Items = guardedItems };
            }
            var views = analysis.Composed.Where(c => c.Entry.Start <= offset && offset <= c.Entry.End).ToList();
            if (views.Count != 0)
            {
                List<CompletionItem> items = new List<CompletionItem>();
                bool incomplete = false;
                foreach (var view in views)
                {
                    var mapped = view.Analysis.Offsets(analysis.Document.Uri, offset, cursor: true).ToList();
                    if (mapped.Count == 0)
                    {
                        var sourcePrevious = view.Analysis.Map.LastOrDefault(m => m.Origin.Uri == analysis.Document.Uri && m.Origin.Span.End <= offset);
                        if (sourcePrevious.Origin != null) { mapped.Add(sourcePrevious.Span.End); }
                    }
                    foreach (int position in mapped)
                    {
                        var part = CompletionWithStatus(view.Analysis.FeatureDocument, position, cancellation);
                        incomplete |= part.IsIncomplete;
                        items.AddRange(part.Items);
                    }
                }
                var distinct = items.DistinctBy(i => (i.Label, i.Kind, i.Detail)).ToList();
                bool truncated = distinct.Count > 512;
                return new CompletionList { IsIncomplete = incomplete || truncated, Items = truncated ? distinct.Take(512).ToList() : distinct };
            }
            List<CompletionItem> result = new List<CompletionItem>();
            HlslSemanticResult? entry = Entry(analysis, offset);
            if (entry == null) { return new CompletionList { Items = result }; }
            IReadOnlyList<HlslToken> tokens = entry.Parse.Lex.Tokens;
            foreach (HlslToken token in tokens)
            {
                if ((token.Kind == HlslTokenKind.String || token.Kind == HlslTokenKind.Character || token.Kind == HlslTokenKind.Directive) &&
                    offset >= token.Span.Start && offset <= token.Span.End) { return new CompletionList { Items = result }; }
                foreach (HlslTrivia trivia in token.LeadingTrivia)
                {
                    if ((trivia.Kind == HlslTriviaKind.BlockComment || trivia.Kind == HlslTriviaKind.LineComment) && offset >= trivia.Span.Start &&
                        (offset < trivia.Span.End || offset == trivia.Span.End && (trivia.Kind == HlslTriviaKind.LineComment || !trivia.Text.EndsWith("*/", StringComparison.Ordinal)))) { return new CompletionList { Items = result }; }
                }
            }
            HlslToken? prefixToken = tokens.LastOrDefault(t => t.Kind == HlslTokenKind.Identifier && t.Span.Start < offset && offset <= t.Span.End);
            string prefix = prefixToken == null ? "" : prefixToken.Text.Substring(0, offset - prefixToken.Span.Start);
            int before = prefixToken?.Span.Start ?? offset;
            HlslToken? previous = tokens.LastOrDefault(t => t.Kind != HlslTokenKind.EndOfFile && t.Span.End <= before);
            HlslToken use = prefixToken ?? tokens.FirstOrDefault(t => t.Span.Start >= offset) ?? tokens[tokens.Count - 1];
            Dictionary<int, int> groups = new Dictionary<int, int>();
            Stack<int> nesting = new Stack<int>();
            foreach (HlslDirective directive in entry.Parse.Lex.Directives)
            {
                if ((directive.Name == "if" || directive.Name == "ifdef" || directive.Name == "ifndef") && directive.BranchId.HasValue) { nesting.Push(directive.BranchId.Value); }
                if (directive.BranchId.HasValue && nesting.Count > 0) { groups[directive.BranchId.Value] = nesting.Peek(); }
                if (directive.Name == "endif" && nesting.Count > 0) { nesting.Pop(); }
            }
            bool Compatible(HlslSymbol symbol)
            {
                return !symbol.BranchPath.Any(left => use.BranchPath.Any(right => left != right && groups[left] == groups[right]));
            }
            IEnumerable<HlslSymbol> candidates;
            if (previous?.Text == ".")
            {
                HlslToken? owner = tokens.LastOrDefault(t => t.Span.End <= previous.Span.Start && t.Kind != HlslTokenKind.EndOfFile);
                HlslType? type = owner == null ? null : entry.ExpressionTypes.Where(p => p.Key.Span.End == owner.Span.End).OrderBy(p => p.Key.Span.Length).Select(p => p.Value).FirstOrDefault();
                if (type != null)
                {
                    var builtin = BuiltinMemberCompletion.TryComplete(type.Name, prefix);
                    if (builtin != null)
                    {
                        return builtin;
                    }
                }
                candidates = type == null ? Array.Empty<HlslSymbol>() : type.StructureCandidates.SelectMany(s => s.Members!.Symbols).Where(s => s.Kind == HlslSymbolKind.Field || s.Kind == HlslSymbolKind.Function);
            }
            else
            {
                HlslScope scope = entry.RootScope;
                bool moved;
                do
                {
                    moved = false;
                    foreach (HlslScope child in scope.Children)
                    {
                        if (child.Span.Start <= offset && (offset < child.Span.End || offset == child.Span.End && !child.IsClosed) && !entry.Symbols.Any(s => ReferenceEquals(s.Members, child))) { scope = child; moved = true; break; }
                    }
                } while (moved);
                List<HlslSymbol> visible = new List<HlslSymbol>();
                HashSet<string> hidden = new HashSet<string>(StringComparer.Ordinal);
                for (HlslScope? current = scope; current != null; current = current.Parent)
                {
                    List<HlslSymbol> local = current.Symbols.Where(s => s.Declaration.Start < offset || s.Kind == HlslSymbolKind.Function || s.Kind == HlslSymbolKind.Structure).ToList();
                    visible.AddRange(local.Where(s => !hidden.Contains(s.Name)));
                    foreach (HlslSymbol symbol in local.Where(s => s.BranchPath.Count == 0)) { hidden.Add(symbol.Name); }
                }
                candidates = visible;
                foreach (string keyword in CompletionKeywords)
                { if (keyword.StartsWith(prefix, StringComparison.Ordinal)) { result.Add(new CompletionItem { Label = keyword, Kind = 14, Detail = "HLSL keyword/type" }); } }
            }
            foreach (IGrouping<string, HlslSymbol> group in candidates.Where(s => Compatible(s) && s.Name.StartsWith(prefix, StringComparison.Ordinal)).GroupBy(s => s.Name))
            {
                HlslSymbol symbol = group.First();
                result.Add(new CompletionItem { Label = symbol.Name, Kind = symbol.Kind == HlslSymbolKind.Function ? 3 : symbol.Kind == HlslSymbolKind.Field ? 5 : 6,
                    Detail = symbol.Type.Name + (group.Count() > 1 ? " (multiple candidates)" : "") });
            }
            return new CompletionList { Items = result };
        }
    }
}
