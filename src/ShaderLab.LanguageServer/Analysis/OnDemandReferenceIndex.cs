using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis
{
    // Discovery is only a candidate oracle. Only guarded postings authenticate references.
    internal sealed class OnDemandReferenceIndex : IDisposable
    {
        // Measured closure workload: 1,018,093 charges. Keep this on-demand-only
        // allowance independent of source lexing, Program parsing and local/legacy work.
        internal const int MaximumSourceSiteWork = 2000000;
        private sealed record Summary(WorkspaceFile File, HashSet<string> Names, bool Unknown,
            IReadOnlyList<string>? Targets = null, DependencySnapshot? Dependencies = null, IndexCoverageGap Gaps = IndexCoverageGap.None);
        private readonly Dictionary<string, Summary> reusableSummaries = new(WorkspaceFileProvider.PathComparer);
        private sealed record ProgramKey(string Path, int Index);
        private sealed record Context(WorkspaceFile File, DependencySnapshot Dependencies,
            IReadOnlyList<RoutedReferencePosting> Postings, IndexCoverageGap Gaps, IReadOnlyList<ReferenceRejectionDetail> RejectionDetails);
        private readonly WorkspaceFileProvider provider;
        private readonly IncludeConfiguration includes;
        private WorkspaceInventoryTransaction inventory;
        private readonly WorkspaceIndexConfiguration configuration;
        private readonly Dictionary<string, Summary> summaries = new(WorkspaceFileProvider.PathComparer);
        private readonly Dictionary<string, HashSet<string>> reverse = new(WorkspaceFileProvider.PathComparer);
        private readonly Dictionary<ProgramKey, Context> cache = new();
        private readonly LinkedList<ProgramKey> recency = new();
        private readonly Dictionary<string, TextSnapshot> responseSources = new(StringComparer.Ordinal);
        private readonly List<Context> responseContexts = new();
        private readonly Dictionary<ProgramKey, Context> responsePrograms = new();
        private sealed record AggregateTarget(ReferenceSource Target, string Name);
        private AggregateTarget? aggregateTarget;
        private readonly HashSet<TextSnapshot> aggregateSnapshots = new(ReferenceEqualityComparer.Instance);
        private long aggregateSourceUnits, aggregateMetadataUnits;
        internal long MaximumAggregateSourceUnits { get; set; } = 16 * 1024 * 1024;
        private const long MaximumAggregateMetadataUnits = 1024 * 1024;
        private DependencySnapshot discoveryDependencies;
        private IEnumerator<bool>? work;
        private CancellationToken token;
        private bool disposed;
        internal string? DiscoveryFailureReason { get; private set; }
        // One bounded active query aggregate survives semantic LRU eviction, but never discovery changes.
        private (string Uri, int Offset, bool Declaration)? aggregateQuery;
        private readonly Dictionary<(string Uri, TextSpan Span), IndexedReference> aggregateSites = new();
        private readonly Dictionary<string, TextSnapshot> aggregateSources = new(StringComparer.Ordinal);
        private readonly HashSet<ProgramKey> aggregatePrograms = new();
        private readonly List<DependencySnapshot> aggregateDependencies = new();
        private readonly ReferenceRejectionDetails aggregateRejectionDetails = new();
        private bool aggregateOverflow;
        private void ClearAggregate()
        {
            aggregateRejectionDetails.Items.Clear();
            aggregateQuery = null; aggregateSites.Clear(); aggregateSources.Clear();
            aggregateSnapshots.Clear(); aggregateSourceUnits = 0; aggregateMetadataUnits = 0;
            aggregatePrograms.Clear(); aggregateDependencies.Clear(); aggregateTarget = null; aggregateOverflow = false;
        }
        private string? candidateName;
        private int candidateCursor;
        internal int MaximumQueryBuilds { get; set; } = 4;
        internal double QueryBudgetMilliseconds { get; set; } = 50;
        internal Action? BeforeContextBuild { get; set; }
        internal bool Completed { get; private set; }
        internal IndexCoverageGap Gaps { get; private set; } = IndexCoverageGap.DiscoveryIncomplete;
        internal int SourceCount => summaries.Count;
        internal int Builds { get; private set; }
        internal int Hits { get; private set; }
        internal int Evictions { get; private set; }
        internal int CacheCount => cache.Count;
        internal string? SelectedTargetUri { get; private set; }
        internal Dictionary<string, double> Timings { get; } = new();
        internal ReferenceRejectionDetails RejectionDetails { get; } = new();
        internal Dictionary<string, int> Rejections { get; } = new();
        internal OnDemandReferenceIndex(WorkspaceFileProvider provider, WorkspaceIndexConfiguration configuration, IncludeConfiguration includes)
        {
            this.provider = provider; this.includes = includes; this.configuration = configuration;
            inventory = new(provider, configuration.Scope);
            discoveryDependencies = new(provider, 4096, 16 * 1024 * 1024);
        }
        internal void Refresh(CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            RejectionDetails.Items.Clear();
            work?.Dispose(); work = null; inventory.Dispose();
            inventory = new(provider, configuration.Scope);
            discoveryDependencies = new(provider, 4096, 16 * 1024 * 1024);
            reusableSummaries.Clear();
            foreach (var pair in summaries) { reusableSummaries[pair.Key] = pair.Value; }
            summaries.Clear(); reverse.Clear(); responseContexts.Clear(); responsePrograms.Clear(); responseSources.Clear(); ClearAggregate();
            foreach (var key in cache.Keys.ToArray())
            {
                var context = cache[key];
                if (!FileCurrent(context.File) || !context.Dependencies.IsCurrent(cancellation))
                { cache.Remove(key); recency.Remove(key); }
            }
            Completed = false; DiscoveryFailureReason = null; Gaps = IndexCoverageGap.DiscoveryIncomplete;
        }
        internal bool Step(CancellationToken cancellation)
        {
            token = cancellation; token.ThrowIfCancellationRequested();
            if (disposed || DiscoveryFailureReason != null || Completed) { return false; }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try { work ??= Discover().GetEnumerator(); return work.MoveNext(); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException || error is HlslTokenLimitException)
            {
                DiscoveryFailureReason = error.Message;
                Gaps |= IndexCoverageGap.DiscoveryIncomplete | (error is HlslTokenLimitException || error.Message.Contains("budget", StringComparison.OrdinalIgnoreCase)
                    ? IndexCoverageGap.BudgetExceeded : IndexCoverageGap.UnknownDependency);
                work?.Dispose();
                return false;
            }
            finally
            {
                Timings["discoveryStepMaxMs"] = Math.Max(Timings.GetValueOrDefault("discoveryStepMaxMs"), clock.Elapsed.TotalMilliseconds);
                Timings["discoveryMs"] = Timings.GetValueOrDefault("discoveryMs") + clock.Elapsed.TotalMilliseconds;
            }
        }
        private IEnumerable<bool> Discover()
        {
            while (inventory.Step(token)) { yield return true; }
            foreach (var file in inventory.Files)
            {
                token.ThrowIfCancellationRequested();
                if (file.Snapshot.Length <= configuration.SourceLimit && reusableSummaries.TryGetValue(file.Path, out var previous) && FileCurrent(previous.File) &&
                    (previous.Dependencies?.IsCurrent(token) ?? true))
                {
                    if (previous.Dependencies != null)
                    { foreach (string dependency in previous.Dependencies.Paths) { discoveryDependencies.Read(dependency, token); } }
                    summaries[file.Path] = previous; Gaps |= previous.Gaps;
                    foreach (string target in previous.Targets ?? Array.Empty<string>()) { AddEdge(target, file.Path); }
                    Rejections["summaryReuses"] = Rejections.GetValueOrDefault("summaryReuses") + 1;
                    yield return true; continue;
                }
                Rejections["summaryBuilds"] = Rejections.GetValueOrDefault("summaryBuilds") + 1;
                if (file.Snapshot.Length > configuration.SourceLimit)
                { Gaps |= IndexCoverageGap.BudgetExceeded; summaries[file.Path] = new(file, new(StringComparer.Ordinal), true, Gaps: IndexCoverageGap.BudgetExceeded); yield return true; continue; }
                HlslLexResult? lex = null;
                try { lex = HlslLexer.Lex(HlslSource.FromDocument(file.Snapshot), token, 8192); }
                catch (HlslTokenLimitException)
                {
                    Gaps |= IndexCoverageGap.BudgetExceeded;
                    summaries[file.Path] = new(file, new(StringComparer.Ordinal), true, Gaps: IndexCoverageGap.BudgetExceeded);
                }
                if (lex == null) { yield return true; continue; }
                bool unknown = lex.Diagnostics.Count != 0;
                IndexCoverageGap summaryGaps = IndexCoverageGap.None;
                var targets = new HashSet<string>(WorkspaceFileProvider.PathComparer);
                var summaryDependencies = new DependencySnapshot(provider, 4096, 16 * 1024 * 1024);
                var names = lex.Tokens.Where(t => t.Kind == HlslTokenKind.Identifier).Select(t => t.Text).ToHashSet(StringComparer.Ordinal);
                foreach (var directive in lex.Directives)
                {
                    token.ThrowIfCancellationRequested();
                    if (directive.Name == "define" || directive.Name == "undef") { unknown = true; }
                    if (directive.Name != "include" && directive.Name != "include_with_pragmas") { continue; }
                    // Re-lex arguments so comments are not mistaken for a path. Continuations
                    // and macro operands stay unknown rather than becoming exclusion evidence.
                    string argument = file.Snapshot.Text.Substring(directive.ArgumentsSpan.Start, directive.ArgumentsSpan.Length);
                    var args = HlslLexer.Lex(new TextSnapshot(argument, 0), token).Tokens.Where(t => t.Kind != HlslTokenKind.EndOfFile).ToArray();
                    string? path = null; bool angled = false;
                    if (!argument.Contains('\\') && args.Length == 1 && args[0].Kind == HlslTokenKind.String && args[0].Text.Length >= 2)
                    { path = args[0].Text[1..^1]; }
                    else if (!argument.Contains('\\') && args.Length >= 3 && args[0].Text == "<" && args[^1].Text == ">")
                    { angled = true; path = string.Concat(args.Skip(1).SkipLast(1).Select(t => t.Text)); }
                    if (path == null) { unknown = true; continue; }
                    var resolution = new IncludeResolver(provider).Resolve(file.Path, path, angled, includes, summaryDependencies, token);
                    // Preserve the discovery-wide read budget as summaries become independently reusable.
                    foreach (string dependency in summaryDependencies.Paths) { discoveryDependencies.Read(dependency, token); }
                    // Missing attempts are edges too: creation can change the consumer set.
                    foreach (string attempt in resolution.Attempts.Where(Path.IsPathFullyQualified))
                    {
                        string target = WorkspaceFileProvider.Normalize(attempt);
                        targets.Add(target); AddEdge(target, file.Path);
                    }
                    if (resolution.File == null) { unknown = true; summaryGaps |= IndexCoverageGap.UnknownDependency; }
                }
                if (unknown) { summaryGaps |= IndexCoverageGap.Unsupported; }
                Gaps |= summaryGaps;
                summaries[file.Path] = new(file, names, unknown, targets.ToArray(), summaryDependencies, summaryGaps);
                yield return true;
            }
            if (!inventory.EnumerationComplete) { Gaps |= IndexCoverageGap.DiscoveryIncomplete; }
            else { Gaps &= ~IndexCoverageGap.DiscoveryIncomplete; }
            reusableSummaries.Clear(); Completed = true;
        }
        private void AddEdge(string target, string consumer)
        {
            if (!reverse.TryGetValue(target, out var consumers)) { reverse[target] = consumers = new(WorkspaceFileProvider.PathComparer); }
            consumers.Add(consumer);
        }
        private IEnumerable<string> Consumers(string path)
        {
            var seen = new HashSet<string>(WorkspaceFileProvider.PathComparer); var pending = new Stack<string>(); pending.Push(path);
            while (pending.Count != 0)
            {
                token.ThrowIfCancellationRequested(); var next = pending.Pop();
                if (!seen.Add(next)) { continue; }
                if (seen.Count > 4096) { throw new IOException("Reverse dependency budget exceeded."); }
                yield return next;
                if (reverse.TryGetValue(next, out var consumers)) { foreach (var consumer in consumers) { pending.Push(consumer); } }
            }
        }
        private bool FileCurrent(WorkspaceFile file)
        {
            var now = provider.Read(file.Path);
            return now != null && now.Uri == file.Uri && now.IsOverlay == file.IsOverlay &&
                (file.IsOverlay ? ReferenceEquals(now.Snapshot, file.Snapshot) : now.Snapshot.Text == file.Snapshot.Text);
        }
        private Context GetContext(ProgramKey key)
        {
            string path = key.Path;
            if (cache.TryGetValue(key, out var old) && FileCurrent(old.File) && old.Dependencies.IsCurrent(token))
            { Hits++; recency.Remove(key); recency.AddLast(key); return old; }
            cache.Remove(key); recency.Remove(key);
            var buildClock = System.Diagnostics.Stopwatch.StartNew();
            BeforeContextBuild?.Invoke();
            token.ThrowIfCancellationRequested();
            var file = provider.Read(path) ?? throw new IOException("Consumer disappeared.");
            // The dependency closure has its own bounded budget; a single-source cap
            // must not also cap all transitively included sources together.
            var dependencies = new DependencySnapshot(provider);
            IndexCoverageGap gaps = IndexCoverageGap.None;
            var postings = new List<RoutedReferencePosting>();
            var contextDetails = new ReferenceRejectionDetails();
            if (file.Snapshot.Length > configuration.SourceLimit)
            { gaps |= IndexCoverageGap.BudgetExceeded; contextDetails.AddSourceAdmission(file.Snapshot.Length, configuration.SourceLimit); }
            else
            {
                var analysis = new DocumentAnalysis(file.AsSourceDocument(Path.GetExtension(path).Equals(".shader", StringComparison.OrdinalIgnoreCase) ? "shaderlab" : "hlsl"), token, true);
                foreach (var posting in RoutedReferencePostings.Build(file, analysis, provider, includes, dependencies, gap => gaps |= gap, token, maximumTokens: 8192, programIndex: key.Index, maximumCallSiteWork: MaximumSourceSiteWork, rejectionDetails: contextDetails, candidateName: candidateName))
                {
                    if (postings.Count >= 32768) { gaps |= IndexCoverageGap.BudgetExceeded; break; }
                    postings.Add(posting);
                }
            }
            var context = new Context(file, dependencies, postings.AsReadOnly(), gaps, contextDetails.Items.AsReadOnly()); Builds++;
            Timings["contextBuildMaxMs"] = Math.Max(Timings.GetValueOrDefault("contextBuildMaxMs"), buildClock.Elapsed.TotalMilliseconds);
            cache[key] = context; recency.AddLast(key);
            while (cache.Count > 8) { cache.Remove(recency.First!.Value); recency.RemoveFirst(); Evictions++; }
            return context;
        }
        internal WorkspaceReferenceResult Query(string uri, int offset, bool declaration, CancellationToken cancellation)
        {
            RejectionDetails.Items.Clear();
            SelectedTargetUri = null;
            Rejections.Remove("selectedTargetStart"); Rejections.Remove("selectedTargetLength");
            Rejections.Remove("candidateOwnerCount"); Rejections.Remove("unprocessedOwnersBeforeExpansion");
            token = cancellation; token.ThrowIfCancellationRequested(); responseContexts.Clear(); responsePrograms.Clear(); responseSources.Clear();
            if (disposed) { return new(Array.Empty<IndexedReference>(), Gaps | IndexCoverageGap.StaleDependency, ReferenceQueryState.Stale); }
            if (DiscoveryFailureReason != null) { return new(Array.Empty<IndexedReference>(), Gaps, ReferenceQueryState.Partial); }
            if (!Completed) { return new(Array.Empty<IndexedReference>(), Gaps, ReferenceQueryState.Building); }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            int initialBuilds = Builds;
            var deferredPrograms = new HashSet<ProgramKey>();
            try
            {
                if (!IsCurrent(token))
                {
                    // A missed event never licenses stale output. Recover the discovery transaction
                    // synchronously under the same inventory budgets; this request remains Stale.
                    Refresh(token);
                    while (Step(token)) { }
                    return new(Array.Empty<IndexedReference>(), Gaps | IndexCoverageGap.StaleDependency, ReferenceQueryState.Stale);
                }
                var file = summaries.Values.FirstOrDefault(s => s.File.Uri == uri)?.File;
                if (file == null) { return new(Array.Empty<IndexedReference>(), Gaps, ReferenceQueryState.UnresolvedTarget); }
                // Candidate spelling only; every emitted use still needs guarded identity proof.
                // Specialized contexts are never reused under a different spelling.
                string? selectedName = ReferenceCandidateName.At(file.Snapshot, offset, token);
                if (candidateName != selectedName) { cache.Clear(); recency.Clear(); ClearAggregate(); candidateName = selectedName; }
                var queryKey = (uri, offset, declaration);
                if (aggregateQuery != queryKey) { ClearAggregate(); aggregateQuery = queryKey; }
                RejectionDetails.AddRange(aggregateRejectionDetails.Items);
                var analysisClock = System.Diagnostics.Stopwatch.StartNew();
                var all = new List<RoutedReferencePosting>(); var analyzed = new HashSet<ProgramKey>();
                IndexCoverageGap gaps = Gaps | IndexCoverageGap.ContextUnprocessed; // No all-variant closure claim.
                bool expandSharedOwners = false;
                void Analyze(string path)
                {
                    if (!summaries.TryGetValue(path, out var summary)) { return; }
                    if (summary.File.Snapshot.Length > configuration.SourceLimit)
                    {
                        gaps |= IndexCoverageGap.BudgetExceeded;
                        RejectionDetails.AddSourceAdmission(summary.File.Snapshot.Length, configuration.SourceLimit);
                        return;
                    }
                    var host = new DocumentAnalysis(summary.File.AsSourceDocument(Path.GetExtension(path).Equals(".shader", StringComparison.OrdinalIgnoreCase) ? "shaderlab" : "hlsl"), token, true);
                    int count = host.Hlsl != null ? 1 : host.EntryPlans.Count;
                    for (int index = 0; index < count; index++)
                    {
                        if (!expandSharedOwners && path == file.Path && host.Hlsl == null && host.EntryPlans.Any(p => p.Program.Span.Start <= offset && offset < p.Program.Span.End) &&
                            !(host.EntryPlans[index].Program.Span.Start <= offset && offset < host.EntryPlans[index].Program.Span.End)) { continue; }
                        var key = new ProgramKey(path, index);
                        if (!analyzed.Add(key)) { continue; }
                        // The active aggregate already retains this Program's proven sites
                        // and dependency capture. Rebuilding an evicted anchor would spend
                        // the sole new-context allowance before an unprocessed sibling.
                        if (aggregateTarget != null && aggregatePrograms.Contains(key)) { continue; }
                        if (responseContexts.Count >= 32) { gaps |= IndexCoverageGap.BudgetExceeded; return; }
                        token.ThrowIfCancellationRequested();
                        // Cached anchor replay must not consume the request's progress
                        // allowance: admit one new bounded context even if time is exhausted.
                        if (!cache.ContainsKey(key) && Builds > initialBuilds &&
                            (Builds - initialBuilds >= MaximumQueryBuilds || analysisClock.Elapsed.TotalMilliseconds >= QueryBudgetMilliseconds))
                        { deferredPrograms.Add(key); gaps |= IndexCoverageGap.BudgetExceeded; continue; }
                        var context = GetContext(key); responseContexts.Add(context); responsePrograms[key] = context; gaps |= context.Gaps;
                        RejectionDetails.AddRange(context.RejectionDetails);
                        all.AddRange(context.Postings); responseSources[context.File.Uri] = context.File.Snapshot;
                        foreach (var p in context.Postings) { responseSources[p.Site.Uri] = p.Site.Source; }
                    }
                }
                // Resolve the requested context first; additional consumers share the bounded budget.
                Analyze(file.Path);
                if (aggregateTarget == null && !all.Any(p => p.Site.Uri == uri && p.Site.Span.Start <= offset && offset < p.Site.Span.End))
                {
                    var owners = Consumers(file.Path).OrderBy(p => p, WorkspaceFileProvider.PathComparer).ToArray();
                    int start = owners.Length == 0 ? 0 : candidateCursor % owners.Length;
                    for (int i = 0; i < owners.Length; i++) { Analyze(owners[(start + i) % owners.Length]); }
                    candidateCursor = owners.Length == 0 ? 0 : (start + MaximumQueryBuilds) % owners.Length;
                }
                var selected = all.Where(p => p.Site.Uri == uri && p.Site.Span.Start <= offset && offset < p.Site.Span.End)
                    .ToArray();
                if (selected.Length == 0 && aggregateTarget == null) { if (!gaps.HasFlag(IndexCoverageGap.BudgetExceeded)) RejectionDetails.Add("candidateSelection", "No proven anchor in query-specialized postings; macro/expanded anchors may be unsupported; coverage is Partial."); return new(Array.Empty<IndexedReference>(), gaps,
                    gaps.HasFlag(IndexCoverageGap.BudgetExceeded) ? ReferenceQueryState.Partial : ReferenceQueryState.UnresolvedTarget); }
                var target = selected.FirstOrDefault();
                var targetSource = aggregateTarget?.Target ?? target!.Target;
                bool targetLocal = target?.Local == true;
                string targetName = aggregateTarget?.Name ?? target!.Symbol.Name;
                SelectedTargetUri = targetSource.Uri;
                Rejections["selectedTargetStart"] = targetSource.Span.Start;
                Rejections["selectedTargetLength"] = targetSource.Span.Length;
                bool Same(ReferenceSource a, ReferenceSource b) => a.Uri == b.Uri && a.Span.Equals(b.Span) && a.Source.Text == b.Source.Text;
                if (selected.Any(p => !Same(p.Target, targetSource) || targetLocal && !p.Context.Equals(target!.Context)))
                { return new(Array.Empty<IndexedReference>(), gaps | IndexCoverageGap.Unsupported, ReferenceQueryState.UnresolvedTarget); }
                if (!targetLocal && Uri.TryCreate(targetSource.Uri, UriKind.Absolute, out var targetUri) && targetUri.IsFile)
                {
                    // A header target can be consumed by sibling Programs in the
                    // anchor shader too. Only Program-local declarations isolate siblings.
                    expandSharedOwners = targetSource.Uri != file.Uri;
                    if (targetSource.Uri == file.Uri)
                    {
                        var host = new DocumentAnalysis(file.AsSourceDocument(Path.GetExtension(file.Path).Equals(".shader", StringComparison.OrdinalIgnoreCase) ? "shaderlab" : "hlsl"), token, true);
                        expandSharedOwners = host.Hlsl == null && !host.EntryPlans.Any(p => p.Program.Span.Start <= targetSource.Span.Start && targetSource.Span.Start < p.Program.Span.End);
                    }
                    // Known owners precede speculative reverse/unknown consumers, regardless
                    // of the broad-candidate cursor. Shared same-file declarations may have
                    // additional Program consumers; Program-local targets retain isolation.
                    Analyze(file.Path);
                    if (!WorkspaceFileProvider.PathComparer.Equals(file.Path, targetUri.LocalPath)) { Analyze(targetUri.LocalPath); }
                    var candidates = Consumers(targetUri.LocalPath).ToHashSet(WorkspaceFileProvider.PathComparer);
                    // Macros/unknown edges may conceal consumers. Never prune these by name.
                    foreach (var summary in summaries.Values.Where(s => s.Unknown)) { candidates.UnionWith(Consumers(summary.File.Path)); }
                    var ordered = candidates.OrderBy(p => p, WorkspaceFileProvider.PathComparer).ToArray();
                    Rejections["candidateOwnerCount"] = ordered.Length;
                    Rejections["unprocessedOwnersBeforeExpansion"] = ordered.Count(path => !aggregatePrograms.Any(p => WorkspaceFileProvider.PathComparer.Equals(p.Path, path)));
                    int start = ordered.Length == 0 ? 0 : candidateCursor % ordered.Length;
                    int next = start;
                    for (int i = 0; i < ordered.Length; i++)
                    {
                        string path = ordered[(start + i) % ordered.Length];
                        int before = Builds;
                        if (summaries.TryGetValue(path, out var summary) && (summary.Unknown || summary.Names.Contains(targetName))) { Analyze(path); }
                        if (Builds != before) { next = (start + i + 1) % ordered.Length; }
                    }
                    candidateCursor = next;
                }
                var result = all.Where(p => (declaration || !p.Declaration) && (targetLocal || p.Local
                    ? target != null && p.Context.Equals(target.Context) && ReferenceEquals(p.Symbol, target!.Symbol) && ReferenceEquals(p.Composition, target!.Composition)
                    : Same(p.Target, targetSource))).DistinctBy(p => (p.Site.Uri, p.Site.Span))
                    .Select(p => new IndexedReference(p.Site.Uri, p.Site.Span, p.Declaration, false)).ToArray();
                if (!targetLocal)
                {
                    // Preflight the whole admission before publishing sites, selection or processed markers.
                    var snapshots = new HashSet<TextSnapshot>(aggregateSnapshots, ReferenceEqualityComparer.Instance);
                    long sourceUnits = aggregateSourceUnits, metadataUnits = aggregateMetadataUnits;
                    void Source(TextSnapshot source) { token.ThrowIfCancellationRequested(); if (snapshots.Add(source)) { sourceUnits += source.Length; } }
                    Source(targetSource.Source);
                    foreach (var pair in responseSources) { Source(pair.Value); if (!aggregateSources.ContainsKey(pair.Key)) { metadataUnits += 1 + pair.Key.Length; } }
                    foreach (var pair in responsePrograms)
                    {
                        if (aggregatePrograms.Contains(pair.Key)) { continue; }
                        Source(pair.Value.File.Snapshot);
                        var retained = pair.Value.Dependencies.RetainedInputs(token);
                        metadataUnits += retained.MetadataUnits + 1 + pair.Key.Path.Length;
                        foreach (var sourceSnapshot in retained.Sources) { Source(sourceSnapshot); }
                    }
                    int newSites = result.Count(item => !aggregateSites.ContainsKey((item.Uri, item.Span)));
                    int newPrograms = responsePrograms.Keys.Count(key => !aggregatePrograms.Contains(key));
                    if (sourceUnits > MaximumAggregateSourceUnits || metadataUnits > MaximumAggregateMetadataUnits ||
                        aggregateSites.Count + newSites > 32768 || aggregatePrograms.Count + newPrograms > 4096)
                    {
                        aggregateOverflow = true;
                        RejectionDetails.Add("aggregateAdmission", "Retained-input budget exceeded: sourceUnits=" + sourceUnits + ", limit=" + MaximumAggregateSourceUnits + ", metadataUnits=" + metadataUnits + ", metadataLimit=" + MaximumAggregateMetadataUnits);
                    }
                    else
                    {
                        aggregateSnapshots.UnionWith(snapshots); aggregateSourceUnits = sourceUnits; aggregateMetadataUnits = metadataUnits;
                        foreach (var item in result) { aggregateSites[(item.Uri, item.Span)] = item; }
                        foreach (var pair in responseSources) { aggregateSources.TryAdd(pair.Key, pair.Value); }
                        aggregateTarget = new AggregateTarget(targetSource, targetName);
                        foreach (var pair in responsePrograms)
                        {
                            if (aggregatePrograms.Add(pair.Key))
                            { aggregateDependencies.Add(pair.Value.Dependencies); aggregateRejectionDetails.AddRange(pair.Value.RejectionDetails); }
                        }
                    }
                    foreach (var pair in aggregateSources) { responseSources[pair.Key] = pair.Value; }
                    result = aggregateSites.Values.Where(r => responseSources.ContainsKey(r.Uri)).ToArray();
                    if (aggregateOverflow) { gaps |= IndexCoverageGap.BudgetExceeded; }
                }
                return new(result, gaps, ReferenceQueryState.Partial);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException || error is HlslTokenLimitException || error is ShaderLab.Preprocessing.GuardedAnalysisException)
            { return new(Array.Empty<IndexedReference>(), Gaps | IndexCoverageGap.UnknownDependency, ReferenceQueryState.Partial); }
            finally
            {
                Timings["queryMs"] = clock.Elapsed.TotalMilliseconds;
                Rejections["semanticBuilds"] = Builds; Rejections["cacheHits"] = Hits; Rejections["cacheEvictions"] = Evictions;
                Rejections["retainedContexts"] = CacheCount; Rejections["queryContexts"] = responseContexts.Count;
                Rejections["aggregateProcessedPrograms"] = aggregatePrograms.Count;
                Rejections["candidateCursor"] = candidateCursor;
                Rejections["aggregateSites"] = aggregateSites.Count;
                Rejections["aggregateRetainedSourceUnits"] = (int)aggregateSourceUnits;
                Rejections["aggregateRetainedMetadataUnits"] = (int)aggregateMetadataUnits;
                Rejections["aggregateRetainedSnapshots"] = aggregateSnapshots.Count;
                Rejections["deferredProgramsThisRequest"] = deferredPrograms.Count;
                Rejections["newContextsThisRequest"] = Builds - initialBuilds;
            }
        }
        internal IEnumerable<WorkspaceFile> TrackedFiles => summaries.Values.Select(s => s.File);
        internal bool IsUnaffectedBy(string path)
        {
            if (disposed || !Completed) { return false; }
            string normalized = WorkspaceFileProvider.Normalize(path);
            if (configuration.Scope.Contains(normalized)) { return false; }
            if (discoveryDependencies.Paths.Any(p => WorkspaceFileProvider.PathComparer.Equals(p, normalized))) { return false; }
            foreach (var summary in summaries.Values)
            {
                if (summary.Dependencies != null && summary.Dependencies.Paths.Any(p => WorkspaceFileProvider.PathComparer.Equals(p, normalized)))
                { return false; }
            }
            return true;
        }
        internal bool CanCommitDiscoveryFailure(WorkspaceReferenceResult result, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            return !disposed && DiscoveryFailureReason != null && result.State == ReferenceQueryState.Partial && result.References.Count == 0 && result.Gaps == Gaps;
        }
        internal TextSnapshot? Source(string uri) => responseSources.GetValueOrDefault(uri) ?? summaries.Values.FirstOrDefault(s => s.File.Uri == uri)?.File.Snapshot;
        internal bool IsCurrent(CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (disposed || !Completed || !inventory.IsCurrent(cancellation) || !discoveryDependencies.IsCurrent(cancellation) || summaries.Values.Any(s => s.Dependencies != null && !s.Dependencies.IsCurrent(cancellation))) { return false; }
            return responseContexts.All(c => FileCurrent(c.File) && c.Dependencies.IsCurrent(cancellation)) &&
                aggregateDependencies.All(d => d.IsCurrent(cancellation));
        }
        public void Dispose() { disposed = true; work?.Dispose(); inventory.Dispose(); cache.Clear(); recency.Clear(); responseContexts.Clear(); responsePrograms.Clear(); responseSources.Clear(); ClearAggregate(); }
    }
}
