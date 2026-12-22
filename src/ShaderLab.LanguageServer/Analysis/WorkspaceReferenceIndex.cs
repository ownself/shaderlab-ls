using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis
{
    internal sealed class WorkspaceIndexConfiguration
    {
        internal WorkspaceIndexConfiguration(WorkspaceIndexScope scope, IEnumerable<string> editableRoots, bool performanceTest = false, bool onDemand = false)
        {
            Scope = scope;
            PerformanceTest = performanceTest;
            OnDemand = onDemand;
            // Reuse the same normalization/validation contract. Empty means navigation only.
            var roots = editableRoots.ToArray();
            EditableRoots = roots.Length == 0 ? Array.Empty<string>() : new WorkspaceIndexScope(roots, Array.Empty<string>()).Roots;
            foreach (string root in EditableRoots)
            { if (!Scope.Contains(root)) { throw new ArgumentException("Editable roots must be within the included index scope."); } }
        }
        internal bool OnDemand { get; }
        internal bool PerformanceTest { get; }
        internal int SourceLimit => PerformanceTest ? 2 * 1024 * 1024 : OnDemand ? 256 * 1024 : WorkspaceReferenceIndex.MaximumSourceCharacters;
        internal int TokenLimit => PerformanceTest ? 131072 : OnDemand ? 32768 : WorkspaceReferenceIndex.MaximumTokens;
        internal WorkspaceIndexScope Scope { get; }
        internal IReadOnlyList<string> EditableRoots { get; }
        internal bool IsEditable(string path) => Scope.Contains(path) && EditableRoots.Any(root =>
            WorkspaceFileProvider.PathComparer.Equals(root, path) || path.StartsWith(
                Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
    }

    internal sealed record IndexedReference(string Uri, TextSpan Span, bool IsDeclaration, bool IsEditable);
    internal enum ReferenceQueryState { Disabled, Building, UnresolvedTarget, Stale, Partial, Complete }
    internal sealed record WorkspaceReferenceResult(IReadOnlyList<IndexedReference> References, IndexCoverageGap Gaps,
        ReferenceQueryState State = ReferenceQueryState.Partial);

    /// <summary>Serialized optional index transaction. All postings retain actual parse/binder owners.</summary>
    internal sealed class WorkspaceReferenceIndex : IDisposable
    {
        internal const int MaximumSourceCharacters = 32768;
        internal const int MaximumTokens = 2048;
        private const int MaximumEntries = 4096;
        private const long MaximumCharacters = 16 * 1024 * 1024;
        private readonly OnDemandReferenceIndex? onDemand;
        private readonly WorkspaceFileProvider provider;
        private readonly WorkspaceIndexConfiguration configuration;
        private readonly IncludeConfiguration? includes;
        private readonly string? automaticProjectRoot;
        private readonly List<RoutedReferencePosting> routedPostings = new();
        private readonly List<DependencySnapshot> routedDependencies = new();
        internal object Generation => inventory.Generation;
        private readonly WorkspaceInventoryTransaction inventory;
        private readonly List<WorkspaceFile> files = new();
        private readonly Dictionary<string, Unit> units = new(StringComparer.Ordinal);
        private readonly Dictionary<HlslSymbol, IReadOnlyList<IndexedReference>> postings = new();
        private IEnumerator<bool>? work;
        private CancellationToken token;
        private long dependencyCharacters;
        private bool disposed;
        private bool completed;
        private IndexCoverageGap gaps = IndexCoverageGap.DiscoveryIncomplete | IndexCoverageGap.ContextUnprocessed;
        private sealed record Unit(WorkspaceFile File, HlslSemanticResult Semantics, bool Editable);
        internal WorkspaceReferenceIndex(WorkspaceFileProvider provider, WorkspaceIndexConfiguration configuration, IncludeConfiguration? includes = null, string? automaticProjectRoot = null)
        {
            this.provider = provider; this.configuration = configuration; this.includes = includes; this.automaticProjectRoot = automaticProjectRoot;
            if (configuration.OnDemand)
            { onDemand = new OnDemandReferenceIndex(provider, configuration, includes ?? new IncludeConfiguration(configuration.Scope.Roots[0])); }
            inventory = new WorkspaceInventoryTransaction(provider, configuration.Scope, configuration.PerformanceTest ? 32768 : MaximumEntries, configuration.PerformanceTest ? 256L * 1024 * 1024 : MaximumCharacters);
        }
        private readonly Dictionary<string, double> timings = new();
        private readonly Dictionary<string, int> rejections = new();
        internal Dictionary<string, double> Timings => onDemand?.Timings ?? timings;
        private readonly ReferenceRejectionDetails rejectionDetails = new();
        internal ReferenceRejectionDetails RejectionDetails => onDemand?.RejectionDetails ?? rejectionDetails;
        internal Dictionary<string, int> Rejections => onDemand?.Rejections ?? rejections;
        private void Measure(string stage, double milliseconds) => Timings[stage] = Timings.GetValueOrDefault(stage) + milliseconds;
        private void Reject(IndexCoverageGap gap)
        {
            gaps |= gap;
            string reason = gap.ToString(); Rejections[reason] = Rejections.GetValueOrDefault(reason) + 1;
        }
        internal string? StopReason { get; private set; }
        internal string? DiscoveryFailureReason => onDemand?.DiscoveryFailureReason;
        internal bool CanCommitDiscoveryFailure(WorkspaceReferenceResult result, CancellationToken token) =>
            !disposed && onDemand?.CanCommitDiscoveryFailure(result, token) == true;
        internal IndexCoverageGap Gaps => onDemand?.Gaps ?? gaps;
        internal string? SelectedTargetUri => onDemand?.SelectedTargetUri;
        internal int SourceCount => onDemand?.SourceCount ?? files.Count;
        internal bool Completed => onDemand?.Completed ?? completed;
        internal bool Step(CancellationToken cancellation)
        {
            if (onDemand != null) { return onDemand.Step(cancellation); }
            token = cancellation;
            if (disposed) { return false; }
            try
            {
                token.ThrowIfCancellationRequested();
                work ??= Build().GetEnumerator();
                bool more = work.MoveNext();
                token.ThrowIfCancellationRequested();
                return more;
            }
            catch (OperationCanceledException) { Dispose(); throw; }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException || error is ShaderLab.Preprocessing.GuardedAnalysisException)
            {
                StopReason = error.Message;
                gaps |= error is IOException && error.Message.Contains("budget", StringComparison.OrdinalIgnoreCase)
                    ? IndexCoverageGap.BudgetExceeded : IndexCoverageGap.UnknownDependency;
                Dispose();
                return false;
            }
        }
        private IEnumerable<bool> Build()
        {
            bool more;
            do
            {
                var inventoryClock = System.Diagnostics.Stopwatch.StartNew();
                more = inventory.Step(token);
                Measure("inventoryMs", inventoryClock.Elapsed.TotalMilliseconds);
                if (more) { yield return true; }
            } while (more);
            if (!inventory.EnumerationComplete) { gaps |= IndexCoverageGap.Unsupported; }
            foreach (WorkspaceFile captured in inventory.Files)
            {
                token.ThrowIfCancellationRequested();
                WorkspaceFile file = captured;
                string path = file.Path;
                if (file.Snapshot.Length > configuration.SourceLimit)
                { gaps |= IndexCoverageGap.BudgetExceeded; yield return true; continue; }
                files.Add(file);
                string? sourceProject = automaticProjectRoot == null ? null : UnityEnvironment.FindProject(path, token);
                if (automaticProjectRoot != null && sourceProject != null && !WorkspaceFileProvider.PathComparer.Equals(sourceProject, automaticProjectRoot))
                { gaps |= IndexCoverageGap.Unsupported; yield return true; continue; }
                if (includes != null)
                {
                    string language = Path.GetExtension(path).Equals(".shader", StringComparison.OrdinalIgnoreCase) ? "shaderlab" : "hlsl";
                    var preflight = HlslLexer.Lex(HlslSource.FromDocument(file.Snapshot), token);
                    if (preflight.Tokens.Count > configuration.TokenLimit) { gaps |= IndexCoverageGap.BudgetExceeded; yield return true; continue; }
                    var routedAnalysis = new DocumentAnalysis(file.AsSourceDocument(language), token);
                    var dependencies = new DependencySnapshot(provider, configuration.PerformanceTest ? 256 : 64, configuration.SourceLimit);
                    foreach (var posting in RoutedReferencePostings.Build(file, routedAnalysis, provider, includes, dependencies, Reject, token, configuration.TokenLimit, Measure, rejectionDetails: RejectionDetails))
                    {
                        if (routedPostings.Count >= (configuration.PerformanceTest ? 1048576 : 32768)) { throw new IOException("Workspace postings budget exceeded."); }
                        routedPostings.Add(posting);
                    }
                    foreach (string dependencyPath in dependencies.Paths)
                    {
                        dependencyCharacters += dependencies.Captured(dependencyPath)?.Snapshot.Length ?? 0;
                        if (dependencyCharacters > (configuration.PerformanceTest ? 256L * 1024 * 1024 : MaximumCharacters)) { throw new IOException("Workspace dependency character budget exceeded."); }
                    }
                    if (!configuration.PerformanceTest && gaps.HasFlag(IndexCoverageGap.BudgetExceeded)) { throw new IOException("Workspace routed transaction budget exceeded."); }
                    routedDependencies.Add(dependencies);
                    yield return true;
                    continue;
                }
                // Without an explicit include environment only standalone binding is certified.
                if (!Path.GetExtension(path).Equals(".hlsl", StringComparison.OrdinalIgnoreCase) &&
                    !Path.GetExtension(path).Equals(".hlsli", StringComparison.OrdinalIgnoreCase))
                { gaps |= IndexCoverageGap.Unsupported; yield return true; continue; }
                var lex = HlslLexer.Lex(HlslSource.FromDocument(file.Snapshot), token);
                if (lex.Tokens.Count > configuration.TokenLimit) { gaps |= IndexCoverageGap.BudgetExceeded; yield return true; continue; }
                if (lex.Directives.Count != 0) { gaps |= IndexCoverageGap.Unsupported; yield return true; continue; }
                var analysis = new DocumentAnalysis(file.AsSourceDocument("hlsl"), token);
                if (analysis.Hlsl == null || analysis.Hlsl.Diagnostics.Count != 0 || analysis.HlslSemantics == null)
                { gaps |= IndexCoverageGap.Unsupported; yield return true; continue; }
                bool editable = configuration.IsEditable(path);
                units.Add(file.Uri, new Unit(file, analysis.HlslSemantics, editable));
                var lists = new Dictionary<HlslSymbol, List<IndexedReference>>();
                foreach (var symbol in analysis.HlslSemantics.Symbols)
                {
                    token.ThrowIfCancellationRequested();
                    lists.Add(symbol, new List<IndexedReference> { new(file.Uri, symbol.Declaration, true, editable) });
                }
                foreach (var binding in analysis.HlslSemantics.Bindings)
                {
                    token.ThrowIfCancellationRequested();
                    if (binding.Candidates.Count == 1 && lists.TryGetValue(binding.Candidates[0], out var list))
                    { list.Add(new IndexedReference(file.Uri, binding.Span, false, editable)); }
                }
                foreach (var pair in lists) { postings.Add(pair.Key, pair.Value.AsReadOnly()); }
                if (analysis.HlslSemantics.Bindings.Any(binding => binding.Candidates.Count != 1)) { gaps |= IndexCoverageGap.Unsupported; }
                yield return true;
            }
            foreach (var dependencies in routedDependencies)
            {
                if (!dependencies.IsCurrent(token)) { throw new IOException("Workspace dependency changed."); }
                yield return true;
            }
            if (!inventory.SourcesCurrent(token)) { throw new IOException("Workspace sources changed."); }
            token.ThrowIfCancellationRequested();
            // All actual scoped sources have been considered. Recorded gaps still veto closure.
            gaps &= ~(IndexCoverageGap.DiscoveryIncomplete | IndexCoverageGap.ContextUnprocessed);
            completed = true;
        }
        private bool FileCurrent(WorkspaceFile file)
        {
            var now = provider.Read(file.Path);
            return now != null && now.IsOverlay == file.IsOverlay && now.Uri == file.Uri &&
                (file.IsOverlay ? ReferenceEquals(now.Snapshot, file.Snapshot) : now.Snapshot.Text == file.Snapshot.Text);
        }
        internal WorkspaceReferenceResult Query(string uri, int offset, bool includeDeclaration, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (onDemand != null) { return onDemand.Query(uri, offset, includeDeclaration, token); }
            if (disposed || !completed)
            { return new WorkspaceReferenceResult(Array.Empty<IndexedReference>(), gaps, disposed || completed ? ReferenceQueryState.Partial : ReferenceQueryState.Building); }
            if (includes != null) { return QueryRouted(uri, offset, includeDeclaration, token); }
            if (!units.TryGetValue(uri, out var unit))
            { return new WorkspaceReferenceResult(Array.Empty<IndexedReference>(), gaps); }
            // Request-local verification is bounded to one small source. No query waits on dispatch-owned work.
            bool current;
            try { current = FileCurrent(unit.File) && inventory.SourcesCurrent(token); }
            catch (IOException) { current = false; }
            catch (UnauthorizedAccessException) { current = false; }
            if (!current)
            { return new WorkspaceReferenceResult(Array.Empty<IndexedReference>(), gaps | IndexCoverageGap.StaleDependency, ReferenceQueryState.Stale); }
            var semantics = unit.Semantics;
            HlslSymbol? symbol = semantics.Symbols.FirstOrDefault(s => Contains(s.Declaration, offset));
            if (symbol == null)
            {
                var binding = semantics.Bindings.FirstOrDefault(b => Contains(b.Span, offset));
                if (binding?.Candidates.Count == 1) { symbol = binding.Candidates[0]; }
            }
            // Only lexical locals/parameters are closed against external consumers. Root globals, fields,
            // overloads, types and computed/member uses need routed cross-context confirmation.
            if (symbol == null || (symbol.Kind != HlslSymbolKind.Parameter &&
                (symbol.Kind != HlslSymbolKind.Variable || symbol.Scope.Parent == null)))
            { return new WorkspaceReferenceResult(Array.Empty<IndexedReference>(), gaps | IndexCoverageGap.Unsupported); }
            var results = new List<IndexedReference>();
            foreach (var posting in postings[symbol])
            {
                token.ThrowIfCancellationRequested();
                if (includeDeclaration || !posting.IsDeclaration) { results.Add(posting); }
            }
            token.ThrowIfCancellationRequested();
            return new WorkspaceReferenceResult(results.AsReadOnly(), gaps, ReferenceQueryState.Partial);
        }
        private WorkspaceReferenceResult QueryRouted(string uri, int offset, bool includeDeclaration, CancellationToken token)
        {
            try
            {
                if (!inventory.IsCurrent(token)) { return new WorkspaceReferenceResult(Array.Empty<IndexedReference>(), gaps | IndexCoverageGap.StaleDependency, ReferenceQueryState.Stale); }
                foreach (var dependency in routedDependencies)
                { if (!dependency.IsCurrent(token)) { return new WorkspaceReferenceResult(Array.Empty<IndexedReference>(), gaps | IndexCoverageGap.StaleDependency, ReferenceQueryState.Stale); } }
            }
            catch (IOException) { return new WorkspaceReferenceResult(Array.Empty<IndexedReference>(), gaps | IndexCoverageGap.StaleDependency, ReferenceQueryState.Stale); }
            catch (UnauthorizedAccessException) { return new WorkspaceReferenceResult(Array.Empty<IndexedReference>(), gaps | IndexCoverageGap.StaleDependency, ReferenceQueryState.Stale); }
            var selected = routedPostings.Where(p => p.Site.Uri == uri && Contains(p.Site.Span, offset)).ToArray();
            if ((long)selected.Length * routedPostings.Count > 100000)
            { return new WorkspaceReferenceResult(Array.Empty<IndexedReference>(), gaps | IndexCoverageGap.BudgetExceeded); }
            if (selected.Length == 0)
            { return new WorkspaceReferenceResult(Array.Empty<IndexedReference>(), gaps, ReferenceQueryState.UnresolvedTarget); }
            // Several consumers may independently select this original declaration. Different
            // declaration sites, or local owners, cannot form one complete query target.
            bool oneTarget = selected.All(p => SameSource(p.Target, selected[0].Target) &&
                (!p.Local && !selected[0].Local || p.Context.Equals(selected[0].Context) &&
                    ReferenceEquals(p.Symbol, selected[0].Symbol) && ReferenceEquals(p.Composition, selected[0].Composition)));
            var result = new List<IndexedReference>();
            var locations = new HashSet<(string, TextSpan)>();
            foreach (var posting in routedPostings)
            {
                token.ThrowIfCancellationRequested();
                if (!includeDeclaration && posting.Declaration) { continue; }
                bool matches = selected.Any(target => target.Local || posting.Local
                    ? target.Context.Equals(posting.Context) && ReferenceEquals(target.Symbol, posting.Symbol) && ReferenceEquals(target.Composition, posting.Composition)
                    : SameSource(target.Target, posting.Target));
                if (!matches || !locations.Add((posting.Site.Uri, posting.Site.Span))) { continue; }
                bool editable = Uri.TryCreate(posting.Site.Uri, UriKind.Absolute, out var fileUri) && fileUri.IsFile && configuration.IsEditable(fileUri.LocalPath);
                result.Add(new IndexedReference(posting.Site.Uri, posting.Site.Span, posting.Declaration, editable));
            }
            token.ThrowIfCancellationRequested();
            return new WorkspaceReferenceResult(result.AsReadOnly(), gaps,
                oneTarget && gaps == IndexCoverageGap.None ? ReferenceQueryState.Complete : ReferenceQueryState.Partial);
        }
        internal bool IsCurrent(CancellationToken cancellation)
        {
            if (onDemand != null) { return onDemand.IsCurrent(cancellation); }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                if (disposed || !completed || !inventory.IsCurrent(cancellation)) { return false; }
                foreach (var dependency in routedDependencies)
                { if (!dependency.IsCurrent(cancellation)) { return false; } }
                cancellation.ThrowIfCancellationRequested(); return true;
            }
            finally { Measure("freshnessMs", clock.Elapsed.TotalMilliseconds); }
        }
        internal TextSnapshot? Source(string uri) => onDemand?.Source(uri) ?? files.FirstOrDefault(f => f.Uri == uri)?.Snapshot ??
            routedPostings.FirstOrDefault(p => p.Site.Uri == uri)?.Site.Source;
        private static bool SameSource(ReferenceSource left, ReferenceSource right) => left.Uri == right.Uri &&
            left.Span.Equals(right.Span) && (ReferenceEquals(left.Source, right.Source) || left.Source.Text == right.Source.Text);
        private static bool Contains(TextSpan span, int offset) => span.Start <= offset && offset < span.End;
        private static bool IsSource(string path) => new[] { ".shader", ".hlsl", ".hlsli", ".cginc", ".cg", ".compute" }
            .Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
        internal bool IsUnaffectedBy(string path) => !disposed && onDemand != null && Completed && onDemand.IsUnaffectedBy(path);
        internal IEnumerable<WorkspaceFile> TrackedFiles => onDemand != null ? onDemand.TrackedFiles : files;
        internal bool RefreshOnDemand(CancellationToken token)
        {
            if (disposed || onDemand == null || !Completed) { return false; }
            onDemand.Refresh(token); return true;
        }
        internal void RetireBuild() { if (!Completed && DiscoveryFailureReason == null) { Dispose(); } }
        public void Dispose() { if (disposed) { return; } disposed = true; onDemand?.Dispose(); work?.Dispose(); inventory.Dispose(); units.Clear(); postings.Clear(); routedPostings.Clear(); routedDependencies.Clear(); files.Clear(); }
    }
}
