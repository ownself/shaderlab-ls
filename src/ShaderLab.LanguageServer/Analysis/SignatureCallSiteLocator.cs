using System;
using System.Collections.Generic;
using ShaderLab.Preprocessing;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;

namespace ShaderLab.LanguageServer.Analysis
{
    internal enum SignatureLocationStatus { Located, NoCall, Unsupported, Incomplete, BudgetExceeded, DependencyFailure }
    internal sealed class SignatureCallSite
    {
        internal SignatureCallSite(RoutedHlslEntry entry, GuardedRegionAnalysis region, HlslNode call, HlslToken identifier,
            HlslBinding? binding, HlslToken open, HlslToken close, TextSpan interval, IReadOnlyList<HlslNode> arguments,
            IReadOnlyList<int> commas, int activeParameter)
        { Entry = entry; Region = region; Call = call; Identifier = identifier; Binding = binding; Open = open; Close = close;
            CursorInterval = interval; Arguments = arguments; Commas = commas; ActiveParameter = activeParameter; }
        internal RoutedHlslEntry Entry { get; }
        internal PresenceConditions Conditions => Entry.Conditions;
        internal GuardedRegionAnalysis Region { get; }
        internal HlslNode Call { get; }
        internal HlslToken Identifier { get; }
        internal HlslBinding? Binding { get; }
        internal HlslToken Open { get; }
        internal HlslToken Close { get; }
        // Both endpoints are included; unlike a source token span, End is a valid cursor.
        internal TextSpan CursorInterval { get; }
        internal IReadOnlyList<HlslNode> Arguments { get; }
        internal IReadOnlyList<int> Commas { get; }
        internal int ActiveParameter { get; }
    }
    internal sealed class SignatureLocationResult
    {
        internal SignatureLocationResult(SignatureLocationStatus status, IReadOnlyList<SignatureCallSite>? sites = null)
        { Status = status; Sites = sites ?? Array.Empty<SignatureCallSite>(); }
        internal SignatureLocationStatus Status { get; }
        // Conditional expansions/include instances remain distinct, even at identical source spans.
        internal IReadOnlyList<SignatureCallSite> Sites { get; }
    }
    // Complete calls only. No parser recovery, declaration lookup, or protocol projection.
    internal static class SignatureCallSiteLocator
    {
        internal static SignatureLocationResult Locate(RoutedHlslEntry entry, string uri, TextSnapshot source, int offset, GuardedCallBudget budget)
        {
            try { return Run(entry, uri, source, offset, budget); }
            catch (GuardedQueryBudgetException) { return new SignatureLocationResult(SignatureLocationStatus.BudgetExceeded); }
        }
        private static SignatureLocationResult Run(RoutedHlslEntry entry, string uri, TextSnapshot source, int offset, GuardedCallBudget budget)
        {
            budget.Tick();
            if (entry.Analysis.Status != GuardedAnalysisStatus.Accepted)
            {
                var status = entry.Analysis.Status;
                return new SignatureLocationResult(status == GuardedAnalysisStatus.BudgetExceeded ? SignatureLocationStatus.BudgetExceeded
                    : status == GuardedAnalysisStatus.DependencyFailure ? SignatureLocationStatus.DependencyFailure
                    : status == GuardedAnalysisStatus.Incomplete ? SignatureLocationStatus.Incomplete : SignatureLocationStatus.Unsupported);
            }
            if (offset < 0 || offset > source.Length) { return new SignatureLocationResult(SignatureLocationStatus.NoCall); }
            var sites = new List<SignatureCallSite>();
            foreach (var region in entry.Analysis.Regions)
            {
                budget.Tick();
                if (!region.Composition.MayContainSourceOffset(uri, offset, cursor: true)) { continue; }
                HlslNode? selected = null; int selectedDepth = -1;
                HlslToken? selectedOpen = null, selectedClose = null; int from = 0, to = 0;
                var pending = new Stack<(HlslNode Node, int Depth)>(); pending.Push((region.Composition.Semantics.Parse.Root, 0));
                while (pending.Count != 0)
                {
                    budget.Tick(); var item = pending.Pop(); var node = item.Node;
                    // Select by enclosure first, including unsupported member/constructor callees.
                    if (node.Kind == HlslNodeKind.CallExpression && node.Elements.Count >= 3
                        && node.Elements[1] is HlslToken open && open.Text == "(" && !open.IsMissing
                        && node.Elements[node.Elements.Count - 1] is HlslToken close && close.Text == ")" && !close.IsMissing
                        && Anchor(region.Composition, open, uri, budget, out var a)
                        && Anchor(region.Composition, close, uri, budget, out var b)
                        && a.SourceParts.Count == 1 && b.SourceParts.Count == 1
                        && a.SourceParts[0].End <= offset && offset <= b.SourceParts[0].Start && item.Depth > selectedDepth)
                    { selected = node; selectedDepth = item.Depth; selectedOpen = open; selectedClose = close; from = a.SourceParts[0].End; to = b.SourceParts[0].Start; }
                    foreach (var element in node.Elements)
                    { budget.Tick(); if (element is HlslNode child) { pending.Push((child, item.Depth + 1)); } }
                }
                if (selected == null) { continue; }
                if (!ConditionalArgumentInputs.CompleteCall(selected, budget.Tick, out var name, out var arguments)
                    || !Validate(region.Composition, selected, uri, source, budget))
                { return new SignatureLocationResult(SignatureLocationStatus.Unsupported); }
                var commas = new List<int>(); int parameter = 0;
                for (int i = 3; i < selected.Elements.Count - 1; i += 2)
                {
                    budget.Tick(); var comma = (HlslToken)selected.Elements[i];
                    if (!Anchor(region.Composition, comma, uri, budget, out var origin)) { return new SignatureLocationResult(SignatureLocationStatus.Unsupported); }
                    int position = origin.SourceParts[0].Start; commas.Add(position);
                    if (offset >= origin.SourceParts[0].End) { parameter++; }
                }
                HlslBinding? binding = null;
                foreach (var candidate in region.Composition.Semantics.Bindings)
                { budget.Tick(); if (candidate.Span.Equals(name!.Span)) { binding = candidate; break; } }
                budget.Candidate(); budget.Fact(); sites.Add(new SignatureCallSite(entry, region, selected, name!, binding, selectedOpen!, selectedClose!,
                    new TextSpan(from, to - from), arguments.AsReadOnly(), commas.AsReadOnly(), parameter));
            }
            budget.Tick(); return new SignatureLocationResult(sites.Count == 0 ? SignatureLocationStatus.NoCall : SignatureLocationStatus.Located, sites.AsReadOnly());
        }
        internal static bool Anchor(ComposedHlsl composition, HlslToken token, string uri, GuardedCallBudget budget, out MacroToken origin)
        {
            origin = null!; bool found = false;
            var map = composition.Map;
            int index = composition.LowerBoundBySpanStart(token.Span.Start, budget.Tick);
            for (int i = index; i < map.Count && map[i].Span.Start == token.Span.Start; i++)
            {
                budget.Tick();
                var mapped = map[i];
                if (!mapped.Span.Equals(token.Span)) { continue; }
                if (found || mapped.Origin.Uri != uri) { return false; }
                origin = mapped.Origin; found = true;
            }
            return found;
        }
        internal static bool Validate(ComposedHlsl composition, HlslNode call, string uri, TextSnapshot source, GuardedCallBudget budget)
        {
            int first = -1, end = -1;
            var map = composition.Map;
            int startIndex = composition.LowerBoundBySpanStart(call.Span.Start, budget.Tick);
            for (int m = startIndex; m < map.Count; m++)
            {
                budget.Tick();
                var mapped = map[m];
                if (mapped.Span.Start >= call.Span.End) { break; }
                if (mapped.Span.End > call.Span.End) { continue; }
                var origin = mapped.Origin;
                if (origin.Uri != uri || origin.Origins.Count != 0 || origin.SourceParts.Count != 1) { return false; }
                var part = origin.SourceParts[0];
                if (part.Start < 0 || part.End > source.Length || part.Length != origin.Text.Length || part.Length == 0
                    || end > part.Start) { return false; }
                if (first < 0) { first = part.Start; }
                if (end >= 0 && !Trivia(source.Text, end, part.Start, budget)) { return false; }
                for (int i = 0; i < part.Length; i++) { budget.Tick(); if (source.Text[part.Start + i] != origin.Text[i]) { return false; } }
                end = part.End;
            }
            if (first < 0) { return false; }
            // Reject aliases/duplicates elsewhere in this composition, without sorting or expanding source characters.
            foreach (var mapped in composition.Map)
            {
                budget.Tick(); if (mapped.Span.Start >= call.Span.Start && mapped.Span.End <= call.Span.End) { continue; }
                if (mapped.Origin.Uri != uri) { continue; }
                foreach (var part in mapped.Origin.SourceParts)
                { budget.Tick(); if (part.Start < end && first < part.End) { return false; } }
            }
            return true;
        }
        private static bool Trivia(string text, int start, int end, GuardedCallBudget budget)
        {
            int i = start;
            while (i < end)
            {
                budget.Tick(); if (char.IsWhiteSpace(text[i])) { i++; continue; }
                if (i + 1 >= end || text[i] != '/') { return false; }
                if (text[i + 1] == '/')
                { i += 2; while (i < end && text[i] != '\r' && text[i] != '\n') { budget.Tick(); i++; } }
                else if (text[i + 1] == '*')
                {
                    i += 2; bool closed = false;
                    while (i + 1 < end) { budget.Tick(); if (text[i] == '*' && text[i + 1] == '/') { i += 2; closed = true; break; } i++; }
                    if (!closed) { return false; }
                }
                else { return false; }
            }
            return true;
        }
    }
}
