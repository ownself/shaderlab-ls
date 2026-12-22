using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis
{
    /// <summary>Conservative invalidation read set, NOT preprocessed semantic visibility.</summary>
    public sealed class EntryDependencies
    {
        private EntryDependencies(DocumentAnalysis analysis, DependencySnapshot snapshot, List<string> limitations) { Analysis = analysis; Snapshot = snapshot; Limitations = limitations.AsReadOnly(); }
        internal DocumentAnalysis Analysis { get; }
        public DependencySnapshot Snapshot { get; }
        public IReadOnlyList<string> Limitations { get; }
        public static EntryDependencies Capture(DocumentAnalysis analysis, WorkspaceFileProvider provider, IncludeConfiguration configuration, CancellationToken token)
        { return CaptureCore(analysis, provider, configuration, token, null, null, false); }
        internal static EntryDependencies Capture(DocumentAnalysis analysis, WorkspaceFileProvider provider, IncludeConfiguration configuration, CancellationToken token, EntryDependencies? previous, bool deferUnsupportedCompatibility = false)
        { return CaptureCore(analysis, provider, configuration, token, null, previous, deferUnsupportedCompatibility); }
        internal static EntryDependencies CaptureCore(DocumentAnalysis analysis, WorkspaceFileProvider provider, IncludeConfiguration configuration, CancellationToken token, Action<int>? entryPrepared, EntryDependencies? previous = null, bool deferUnsupportedCompatibility = false)
        {
            DependencySnapshot snapshot = new DependencySnapshot(provider);
            List<string> lexicalLimitations = new List<string>();
            List<string> routedLimitations = new List<string>();
            IncludeResolver resolver = new IncludeResolver(provider);
            HashSet<string> visited = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            long characters = 0;
            if (!Uri.TryCreate(analysis.Document.Uri, UriKind.Absolute, out Uri? uri) || !uri.IsFile) { return new EntryDependencies(analysis, snapshot, lexicalLimitations); }
            string rootLocalPath = uri.LocalPath;
            Dictionary<TextSpan, HlslLexResult>? embeddedLex = null;
            if (analysis.EmbeddedHlsl.Count > 0)
            {
                embeddedLex = new Dictionary<TextSpan, HlslLexResult>(analysis.EmbeddedHlsl.Count);
                foreach (var embedded in analysis.EmbeddedHlsl)
                {
                    if (embedded.Parse != null) { embeddedLex[embedded.Program.ContentSpan] = embedded.Parse.Lex; }
                }
            }
            void Visit(HlslSource source, string path, int depth)
            {
                token.ThrowIfCancellationRequested();
                if (depth >= 32 || (characters += source.ContentSpan.Length) > 16 * 1024 * 1024) { throw new WorkspaceResourceLimitException("Include traversal budget exceeded."); }
                HlslLexResult lex;
                if (depth == 0 && path == rootLocalPath && analysis.Hlsl != null && source.ContentSpan.Equals(analysis.Hlsl.Lex.Source.ContentSpan))
                {
                    lex = analysis.Hlsl.Lex;
                }
                else if (depth == 0 && path == rootLocalPath && embeddedLex != null && embeddedLex.TryGetValue(source.ContentSpan, out var preLex))
                {
                    lex = preLex;
                }
                else
                {
                    lex = HlslLexer.Lex(source, token);
                }
                foreach (HlslDirective directive in lex.Directives)
                {
                    token.ThrowIfCancellationRequested();
                    if (directive.Name != "include" && directive.Name != "include_with_pragmas") { continue; }
                    string argument = source.Document.Text.Substring(directive.ArgumentsSpan.Start, directive.ArgumentsSpan.Length).Trim();
                    bool angled = argument.StartsWith("<", StringComparison.Ordinal);
                    char close = angled ? '>' : '"';
                    if ((!angled && !argument.StartsWith("\"", StringComparison.Ordinal)) || argument.IndexOf(close, 1) < 0)
                    { if (lexicalLimitations.Count < 64) { lexicalLimitations.Add("Macro-based include dependency deferred."); } continue; }
                    string include = argument.Substring(1, argument.IndexOf(close, 1) - 1);
                    IncludeResolution resolution = resolver.Resolve(path, include, angled, configuration, snapshot, token);
                    if (resolution.FailureKind == IncludeFailureKind.ResourceLimit) { throw new WorkspaceResourceLimitException(resolution.Problem!); }
                    if (resolution.File == null)
                    { if (lexicalLimitations.Count < 64) { lexicalLimitations.Add(resolution.Problem ?? "Include not found."); } continue; }
                    WorkspaceFile file = resolution.File;
                    if (visited.Add(file.Path)) { Visit(HlslSource.FromDocument(file.Snapshot), file.Path, depth + 1); }
                }
            }
            try
            {
                visited.Add(Path.GetFullPath(uri.LocalPath));
                if (analysis.Hlsl != null) { Visit(analysis.Hlsl.Lex.Source, uri.LocalPath, 0); }
                foreach (HlslEntryPlan plan in analysis.EntryPlans)
                { foreach (var segment in plan.Segments) { Visit(HlslSource.FromEmbedded(analysis.Source, segment), uri.LocalPath, 0); } }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException)
            { if (lexicalLimitations.Count < 64) { lexicalLimitations.Add(error.Message); } }
            var pendingAttachments = new List<Action>();
            int routedCount = 0;
            bool allAcceptedWithoutGaps = true;
            IReadOnlyList<RoutedHlslEntry>? reusableEntries = previous != null && previous.Analysis.RoutedEntries.Count > 1 && previous.Snapshot.IsCurrent(token)
                ? previous.Analysis.RoutedEntries
                : null;
            void CommitEntry(TextSpan span, RoutedHlslEntry routed)
            {
                routedCount++;
                pendingAttachments.Add(() => analysis.RoutedEntries.Add(routed));
                entryPrepared?.Invoke(pendingAttachments.Count);
                if (routed.Analysis.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted)
                {
                    if (routed.Preprocessing.DependencyGaps.Count != 0) { allAcceptedWithoutGaps = false; }
                    pendingAttachments.Add(() =>
                    {
                        if (analysis.Hlsl != null) { analysis.Guarded = routed.Analysis; analysis.GuardedConditions = routed.Conditions; }
                        else { analysis.GuardedEntries.Add((span, routed.Analysis, routed.Conditions)); }
                    });
                }
                else
                {
                    allAcceptedWithoutGaps = false;
                    routedLimitations.AddRange(System.Linq.Enumerable.Take(routed.Analysis.Limitations, Math.Max(0, 64 - routedLimitations.Count)));
                    if (routed.Analysis.MissingMemberCompletion != null) { return; }
                    // For large/multi-include interactive documents, defer UnsupportedAnalysis
                    // compatibility to lazy feature queries (Hover/Definition/Completion) so background
                    // diagnostics on mid-typing edits never run a redundant legacy preprocessing pass.
                    if (!deferUnsupportedCompatibility || routed.Analysis.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.Incomplete)
                    {
                        var reason = routed.Analysis.Status == ShaderLab.Preprocessing.GuardedAnalysisStatus.Incomplete ? HlslCompatibilityReason.EditorRecovery : HlslCompatibilityReason.UnsupportedAnalysis;
                        foreach (var composition in routed.Compatibility(token, reason))
                        { pendingAttachments.Add(() => analysis.Composed.Add((span, composition))); }
                    }
                }
            }
            RoutedHlslEntry? FindReusable(TextSpan span, IReadOnlyList<HlslSource> segmentList)
            {
                if (reusableEntries == null) { return null; }
                for (int i = 0; i < reusableEntries.Count; i++)
                {
                    if (ReferenceEquals(reusableEntries[i].EnvironmentIdentity, configuration) && reusableEntries[i].MatchesPlan(span, segmentList))
                    { return reusableEntries[i]; }
                }
                return null;
            }
            if (analysis.Hlsl != null)
            {
                var segmentList = new[] { analysis.Hlsl.Lex.Source };
                var routed = FindReusable(analysis.Hlsl.Lex.Source.ContentSpan, segmentList)
                    ?? new RoutedHlslEntry(analysis.Hlsl.Lex.Source.ContentSpan, segmentList, analysis.Document.Uri, provider, configuration, snapshot, analysis.Source, token);
                CommitEntry(analysis.Hlsl.Lex.Source.ContentSpan, routed);
            }
            if (analysis.EntryPlans.Count >= 2 && entryPrepared == null)
            {
                int planCount = analysis.EntryPlans.Count;
                var spans = new TextSpan[planCount];
                var segmentLists = new IReadOnlyList<HlslSource>[planCount];
                var results = new RoutedHlslEntry[planCount];
                int toBuild = 0;
                for (int i = 0; i < planCount; i++)
                {
                    var plan = analysis.EntryPlans[i];
                    spans[i] = plan.Program.ContentSpan;
                    segmentLists[i] = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(plan.Segments, segment => HlslSource.FromEmbedded(analysis.Source, segment)));
                    var reused = FindReusable(spans[i], segmentLists[i]);
                    if (reused != null) { results[i] = reused; }
                    else { toBuild++; }
                }
                if (toBuild >= 2)
                {
                    try
                    {
                        Parallel.For(0, planCount, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Min(toBuild, Environment.ProcessorCount) }, i =>
                        {
                            if (results[i] != null) { return; }
                            results[i] = new RoutedHlslEntry(spans[i], segmentLists[i], analysis.Document.Uri, provider, configuration, snapshot, analysis.Source, token);
                        });
                    }
                    catch (AggregateException aggregate)
                    {
                        var flattened = aggregate.Flatten();
                        foreach (var inner in flattened.InnerExceptions)
                        {
                            if (inner is OperationCanceledException) { ExceptionDispatchInfo.Capture(inner).Throw(); }
                        }
                        ExceptionDispatchInfo.Capture(flattened.InnerExceptions[0]).Throw();
                    }
                }
                else
                {
                    for (int i = 0; i < planCount; i++)
                    {
                        if (results[i] == null)
                        { results[i] = new RoutedHlslEntry(spans[i], segmentLists[i], analysis.Document.Uri, provider, configuration, snapshot, analysis.Source, token); }
                    }
                }
                for (int i = 0; i < planCount; i++) { CommitEntry(spans[i], results[i]); }
            }
            else
            {
                foreach (var plan in analysis.EntryPlans)
                {
                    var span = plan.Program.ContentSpan;
                    var segmentList = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(plan.Segments, segment => HlslSource.FromEmbedded(analysis.Source, segment)));
                    var routed = FindReusable(span, segmentList)
                        ?? new RoutedHlslEntry(span, segmentList, analysis.Document.Uri, provider, configuration, snapshot, analysis.Source, token);
                    CommitEntry(span, routed);
                }
            }
            token.ThrowIfCancellationRequested();
            foreach (var publish in pendingAttachments) { publish(); }
            // When every routed entry succeeded with no dependency gaps, any lexical-only
            // missing include belonged to an inactive preprocessor branch under the active profile/variant.
            List<string> limitations;
            if (routedCount > 0 && allAcceptedWithoutGaps) { limitations = routedLimitations; }
            else
            {
                limitations = lexicalLimitations;
                if (limitations.Count < 64) { limitations.AddRange(System.Linq.Enumerable.Take(routedLimitations, 64 - limitations.Count)); }
            }
            return new EntryDependencies(analysis, snapshot, limitations);
        }
    }
}
