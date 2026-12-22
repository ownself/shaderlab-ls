using System;
using System.Collections.Generic;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis
{
    /// <summary>Adapts completed real routes only. Does not synthesize environments or mark references confirmed.</summary>
    public static class AnalysisIndexCoverage
    {
        public static IReadOnlyList<IndexContextCoverage> Capture(DocumentAnalysis analysis,
            EntryDependencies dependencies, Func<CancellationToken, bool> isEntryCurrent,
            CancellationToken cancellation = default)
        {
            ArgumentNullException.ThrowIfNull(analysis);
            ArgumentNullException.ThrowIfNull(dependencies);
            ArgumentNullException.ThrowIfNull(isEntryCurrent);
            if (!ReferenceEquals(dependencies.Analysis, analysis))
            { throw new ArgumentException("Dependencies belong to a different analysis capture.", nameof(dependencies)); }
            var contexts = new List<IndexContextCoverage>();
            foreach (RoutedHlslEntry route in analysis.RoutedEntries)
            {
                cancellation.ThrowIfCancellationRequested();
                object? program = null;
                if (analysis.Hlsl != null) { program = analysis.Hlsl; }
                else
                {
                    foreach (var plan in analysis.EntryPlans)
                    { if (plan.Program.ContentSpan.Equals(route.Span)) { program = plan.Program; break; } }
                }
                if (program == null) { throw new InvalidOperationException("Route has no actual analysis Program owner."); }
                IndexCoverageGap gap = IndexCoverageGap.ContextUnprocessed;
                gap |= route.Analysis.Status switch
                {
                    GuardedAnalysisStatus.Accepted => IndexCoverageGap.None,
                    GuardedAnalysisStatus.BudgetExceeded => IndexCoverageGap.BudgetExceeded,
                    GuardedAnalysisStatus.DependencyFailure => IndexCoverageGap.UnknownDependency,
                    _ => IndexCoverageGap.Unsupported
                };
                if (dependencies.Limitations.Count != 0) { gap |= IndexCoverageGap.UnknownDependency; }
                contexts.Add(new IndexContextCoverage(new IndexContextIdentity(analysis.Document, program,
                    route.CompositionIdentity, route.EnvironmentIdentity), gap, token =>
                    {
                        token.ThrowIfCancellationRequested();
                        bool current = isEntryCurrent(token) && dependencies.Snapshot.IsCurrent(token);
                        token.ThrowIfCancellationRequested();
                        return current;
                    }));
            }
            cancellation.ThrowIfCancellationRequested();
            return contexts.AsReadOnly();
        }
    }
}
