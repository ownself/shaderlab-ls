using System;
using System.Collections.Generic;
using System.Threading;

namespace ShaderLab.LanguageServer.Analysis
{
    // Entry-owned source interval radix index. Half-open SourceParts are indexed verbatim;
    // overlapping macro expansions remain separate records, never deduplicated by location.
    internal sealed class GuardedCallSites
    {
        internal sealed class Site
        {
            internal Site(GuardedRegionAnalysis region, int mapped, bool possible, bool completionOnly = false)
            { Region = region; Mapped = mapped; Possible = possible; CompletionOnly = completionOnly; }
            internal bool CompletionOnly { get; }
            internal GuardedRegionAnalysis Region { get; }
            internal int Mapped { get; }
            internal bool Possible { get; }
        }
        private sealed class Node
        {
            internal Node? Left, Right;
            internal List<Site>? Sites;
            internal bool Possible, CompletionPossible;
        }
        private sealed class Root
        {
            internal Node Node = new Node();
            internal long End = 1;
        }
        private readonly Dictionary<string, Root> roots = new Dictionary<string, Root>(StringComparer.Ordinal);
        private Dictionary<string, Root> completionRoots = new Dictionary<string, Root>(StringComparer.Ordinal);
        internal GuardedQueryStatus CompletionIndexStatus { get; private set; } = GuardedQueryStatus.Resolved;
        private int work;
        internal int WorkCount => work;
        internal static GuardedCallSites Build(IReadOnlyList<GuardedRegionAnalysis> regions, CancellationToken cancellation, int maximumWork = 16000000, int maximumCompletionWork = 16000000)
        {
            var index = new GuardedCallSites();
            void Tick()
            {
                cancellation.ThrowIfCancellationRequested();
                if (++index.work > maximumWork) { throw new BuildBudgetException("sourceSites", index.work, maximumWork); }
            }
            foreach (var region in regions)
            {
                Tick(); var map = region.Composition.Map;
                for (int i = 0; i < map.Count; i++)
                {
                    Tick(); var token = map[i].Origin;
                    var site = new Site(region, map[i].Span.Start, i >= 2 && map[i - 1].Origin.Text == "." && map[i - 2].Origin.Text == ")");
                    foreach (var part in token.SourceParts)
                    {
                        Tick(); if (part.Length == 0) { continue; }
                        Add(index.roots, token.Uri, part.Start, part.End, site, Tick);
                    }
                }
            }
            // Optional discovery never spends the legacy counter or publishes a partial tree.
            var staged = new Dictionary<string, Root>(StringComparer.Ordinal);
            int completionWork = 0;
            void CompletionTick()
            {
                cancellation.ThrowIfCancellationRequested();
                if (++completionWork > maximumCompletionWork) { throw new BuildBudgetException("completionSites", completionWork, maximumCompletionWork); }
            }
            try
            {
                foreach (var region in regions)
                {
                    CompletionTick(); var map = region.Composition.Map;
                    for (int i = 0; i < map.Count; i++)
                    {
                        CompletionTick(); var token = map[i].Origin;
                        var site = new Site(region, map[i].Span.Start, i >= 2 && map[i - 1].Origin.Text == "." && map[i - 2].Origin.Text == ")", completionOnly: true);
                        foreach (var origin in token.Origins)
                        {
                            CompletionTick();
                            foreach (var part in origin.Call.SourceParts)
                            {
                                CompletionTick(); if (part.Length == 0) { continue; }
                                Add(staged, origin.Call.Uri, part.Start, part.End, site, CompletionTick);
                            }
                        }
                    }
                }
                index.completionRoots = staged;
            }
            catch (BuildBudgetException) { index.CompletionIndexStatus = GuardedQueryStatus.BudgetExceeded; }
            return index;
        }
        // Grow only the unused high prefix. Old intervals remain in the left subtree;
        // no records are merged or reinserted, including overlapping macro origins.
        private static void Add(Dictionary<string, Root> roots, string uri, int from, int to, Site site, Action tick)
        {
            if (!roots.TryGetValue(uri, out var root)) { root = new Root(); roots.Add(uri, root); }
            while (root.End < to)
            {
                tick(); root.Node = new Node { Left = root.Node }; root.End *= 2;
            }
            Insert(root.Node, 0, root.End, from, to, site, tick);
        }
        // Fixed maximum depth 31, no source ordering/sorting assumption or unbounded recursion.
        private static void Insert(Node node, long start, long end, int from, int to, Site site, Action tick)
        {
            tick();
            if (from <= start && end <= to)
            {
                if (node.Sites == null) { node.Sites = new List<Site>(); }
                node.Sites.Add(site); node.Possible |= site.Possible && !site.CompletionOnly;
                node.CompletionPossible |= site.Possible; return;
            }
            long middle = (start + end) / 2;
            if (from < middle) { if (node.Left == null) { node.Left = new Node(); } Insert(node.Left, start, middle, from, to, site, tick); }
            if (to > middle) { if (node.Right == null) { node.Right = new Node(); } Insert(node.Right, middle, end, from, to, site, tick); }
        }
        // Each index requires at most 32 probes; legacy queries never visit invocation records.
        internal bool HasPossible(string uri, int offset, CancellationToken cancellation)
        { return HasPossible(uri, offset, () => cancellation.ThrowIfCancellationRequested()); }
        internal bool HasPossible(string uri, int offset, Action tick, bool completion = false)
        {
            if (Probe(roots)) { return true; }
            return completion && Probe(completionRoots);
            bool Probe(Dictionary<string, Root> selectedRoots)
            {
                tick();
                if (offset < 0 || !selectedRoots.TryGetValue(uri, out var root) || offset >= root.End) { return false; }
                var node = root.Node;
                long start = 0, end = root.End;
                while (node != null)
                {
                    tick(); if (completion ? node.CompletionPossible : node.Possible) { return true; }
                    long middle = (start + end) / 2;
                    if (offset < middle) { node = node.Left; end = middle; } else { node = node.Right; start = middle; }
                }
                return false;
            }
        }
        internal IEnumerable<Site> Discover(string uri, int offset, GuardedCallBudget budget, bool completion = false)
        {
            foreach (var site in Probe(roots)) { yield return site; }
            if (completion) { foreach (var site in Probe(completionRoots)) { yield return site; } }
            IEnumerable<Site> Probe(Dictionary<string, Root> selectedRoots)
            {
                budget.Tick(); if (offset < 0 || !selectedRoots.TryGetValue(uri, out var root) || offset >= root.End) { yield break; }
                var node = root.Node;
                long start = 0, end = root.End;
                while (node != null)
                {
                    budget.Tick();
                    if (node.Sites != null) { foreach (var site in node.Sites) { budget.Tick(); yield return site; } }
                    long middle = (start + end) / 2;
                    if (offset < middle) { node = node.Left; end = middle; } else { node = node.Right; start = middle; }
                }
            }
        }
        internal sealed class BuildBudgetException : Exception { internal BuildBudgetException(string stage, int consumed, int limit) : base("Guarded source-site index work budget exceeded (stage=" + stage + ", consumed=" + consumed + ", limit=" + limit + ").") { } }
    }
}
