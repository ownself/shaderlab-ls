using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using ShaderLab.Semantics;
using ShaderLab.Text;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis
{
    // Request-owned strict bindings only. No workspace discovery or written-navigation fallback.
    internal sealed class CurrentDocumentReferences
    {
        internal WorkspaceReferenceResult Result { get; private set; } = new(Array.Empty<IndexedReference>(), IndexCoverageGap.None, ReferenceQueryState.UnresolvedTarget);
        internal Dictionary<string, double> Timings { get; } = new();
        internal ReferenceRejectionDetails RejectionDetails { get; } = new();
        internal Dictionary<string, int> Rejections { get; } = new();
        private readonly List<RoutedReferencePosting> postings = new();
        private readonly DependencySnapshot dependencies;
        internal string Scope { get; private set; } = "currentProgram";
        internal CurrentDocumentReferences(WorkspaceFile file, DocumentAnalysis analysis, WorkspaceFileProvider provider,
            IncludeConfiguration configuration, int offset, bool includeDeclaration, CancellationToken token, int sourceLimit = WorkspaceReferenceIndex.MaximumSourceCharacters, bool onDemand = false)
        {
            // Use the bounded dependency-closure budget, not the single-source limit.
            dependencies = new DependencySnapshot(provider);
            var clock = Stopwatch.StartNew();
            IndexCoverageGap gaps = IndexCoverageGap.None;
            void Reject(IndexCoverageGap gap)
            {
                gaps |= gap; string reason = gap.ToString();
                Rejections[reason] = Rejections.GetValueOrDefault(reason) + 1;
            }
            if (file.Snapshot.Length > sourceLimit)
            { Reject(IndexCoverageGap.BudgetExceeded); RejectionDetails.AddSourceAdmission(file.Snapshot.Length, sourceLimit); }
            else
            {
                // Program-local selections must not bind siblings. Shared selections still
                // inspect every actual owner, preserving ambiguous-local rejection.
                int? programIndex = null;
                for (int i = 0; i < analysis.EntryPlans.Count; i++)
                {
                    var span = analysis.EntryPlans[i].Program.Span;
                    if (span.Start <= offset && offset < span.End) { programIndex = i; break; }
                }
                foreach (var posting in RoutedReferencePostings.Build(file, analysis, provider, configuration, dependencies, Reject, token,
                    measure: (stage, elapsed) =>
                    {
                        Timings[stage] = Timings.GetValueOrDefault(stage) + elapsed;
                        if (stage == "structureAndBindingMs") { Rejections["programBuilds"] = Rejections.GetValueOrDefault("programBuilds") + 1; }
                    }, programIndex: programIndex, rejectionDetails: RejectionDetails,
                    maximumTokens: onDemand ? 32768 : WorkspaceReferenceIndex.MaximumTokens,
                    maximumCallSiteWork: onDemand ? OnDemandReferenceIndex.MaximumSourceSiteWork : 20000,
                    candidateName: ReferenceCandidateName.At(file.Snapshot, offset, token)))
                { postings.Add(posting); }
            }
            Timings["analysisAndPostingsMs"] = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            var selected = postings.Where(p => p.Site.Uri == file.Uri && p.Site.Span.Start <= offset && offset < p.Site.Span.End).ToArray();
            if (selected.Length != 1) { if (!gaps.HasFlag(IndexCoverageGap.BudgetExceeded)) { Reject(IndexCoverageGap.Unsupported); } }
            else
            {
                var target = selected[0];
                bool local = target.Symbol.Kind == HlslSymbolKind.Parameter ||
                    target.Symbol.Kind == HlslSymbolKind.Variable && target.Local;
                if (!local && target.Symbol.Kind != HlslSymbolKind.Function) { Reject(IndexCoverageGap.Unsupported); }
                else
                {
                    Scope = local ? "currentOwner" : "currentProgram";
                    var sites = postings.Where(p => p.Context.Equals(target.Context) && ReferenceEquals(p.Symbol, target.Symbol) &&
                        ReferenceEquals(p.Composition, target.Composition) && (includeDeclaration || !p.Declaration))
                        .DistinctBy(p => (p.Site.Uri, p.Site.Span))
                        .Select(p => new IndexedReference(p.Site.Uri, p.Site.Span, p.Declaration, false)).ToArray();
                    // Function consumers outside this Program are deliberately not discovered here.
                    Result = new(sites, gaps, local && gaps == IndexCoverageGap.None ? ReferenceQueryState.Complete : ReferenceQueryState.Partial);
                }
            }
            if (Result.State == ReferenceQueryState.UnresolvedTarget) { Result = Result with { Gaps = gaps }; }
            token.ThrowIfCancellationRequested();
            Timings["selectionMs"] = clock.Elapsed.TotalMilliseconds;
        }
        internal TextSnapshot? Source(string uri) => postings.FirstOrDefault(p => p.Site.Uri == uri)?.Site.Source;
        internal bool IsCurrent(CancellationToken token)
        {
            var clock = Stopwatch.StartNew();
            bool current = dependencies.IsCurrent(token);
            Timings["freshnessMs"] = clock.Elapsed.TotalMilliseconds;
            return current;
        }
    }
}
