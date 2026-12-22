using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis
{
    /// <summary>Owns one entry's accepted analysis and a bounded, lazy compatibility attempt.</summary>
    public enum HlslCompatibilityReason { UnsupportedAnalysis, UnsupportedQuery, EditorRecovery }
    public sealed class RoutedHlslEntry
    {
        private readonly IReadOnlyList<HlslSource> segments;
        private readonly string uri;
        private readonly WorkspaceFileProvider provider;
        private readonly IncludeConfiguration configuration;
        private readonly DependencySnapshot snapshot;
        private readonly TextSnapshot host;
        private List<ComposedHlsl>? compatibility;
        private readonly IReadOnlyList<InitialMacroSeed>? effectiveInitialMacros;
        public RoutedHlslEntry(TextSpan span, IEnumerable<HlslSource> segments, string uri, WorkspaceFileProvider provider, IncludeConfiguration configuration, DependencySnapshot snapshot, TextSnapshot host, CancellationToken cancellation)
        {
            Span = span; this.segments = segments.ToList().AsReadOnly(); this.uri = uri; this.provider = provider;
            this.configuration = configuration; this.snapshot = snapshot; this.host = host;
            var guarded = GuardedEntry.BuildSegments(this.segments, uri, provider, configuration, cancellation, snapshot);
            effectiveInitialMacros = guarded.EffectiveInitialMacros;
            Preprocessing = guarded.Preprocessing;
            Conditions = guarded.Preprocessing.Conditions;
            Analysis = GuardedDeclarations.BuildStructural(guarded.Preprocessing, snapshot, uri, host, cancellation);
        }
        // These are actual retained composition/configuration owners, never path aliases.
        internal object CompositionIdentity => segments;
        internal object EnvironmentIdentity => configuration;
        internal bool MatchesPlan(TextSpan span, IReadOnlyList<HlslSource> candidateSegments)
        {
            if (!Span.Equals(span) || segments.Count != candidateSegments.Count) { return false; }
            for (int i = 0; i < segments.Count; i++)
            {
                var a = segments[i];
                var b = candidateSegments[i];
                if (!a.ContentSpan.Equals(b.ContentSpan)) { return false; }
                if (string.CompareOrdinal(a.Document.Text, a.ContentSpan.Start, b.Document.Text, b.ContentSpan.Start, a.ContentSpan.Length) != 0)
                { return false; }
            }
            return true;
        }
        public TextSpan Span { get; }
        public bool ContainsSourceOffset(int offset)
        { return segments.Any(s => s.ContentSpan.Start <= offset && offset < s.ContentSpan.End); }
        internal bool ContainsSourceOffset(int offset, Action tick)
        {
            foreach (var segment in segments)
            { tick(); if (segment.ContentSpan.Start <= offset && offset < segment.ContentSpan.End) { return true; } }
            return false;
        }
        public GuardedDeclarations Analysis { get; }
        public GuardedPreprocessingResult Preprocessing { get; }
        private GuardedDeclarations? definitionProjection;
        public GuardedDeclarations? DefinitionProjection(CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!Preprocessing.HasDefinitionProjection || (Preprocessing.Status != GuardedAnalysisStatus.DependencyFailure && Preprocessing.Status != GuardedAnalysisStatus.ConditionalFailure)) { return null; }
            if (definitionProjection != null) { return definitionProjection; }
            var pending = GuardedDeclarations.BuildDefinitionProjection(Preprocessing, snapshot, uri, host, cancellation);
            cancellation.ThrowIfCancellationRequested(); definitionProjection = pending; return pending;
        }
        internal TextSnapshot? PhysicalSource(string sourceUri)
        { return sourceUri == uri ? host : Uri.TryCreate(sourceUri, UriKind.Absolute, out var file) && file.IsFile ? snapshot.Captured(file.LocalPath)?.Snapshot : null; }
        public PresenceConditions Conditions { get; }
        public bool CompatibilityAttempted { get; private set; }
        public IReadOnlyList<string> CompatibilityLimitations { get; private set; } = Array.Empty<string>();
        public IReadOnlyList<ComposedHlsl> Compatibility(CancellationToken cancellation, HlslCompatibilityReason reason = HlslCompatibilityReason.UnsupportedQuery)
        {
            cancellation.ThrowIfCancellationRequested();
            if (reason == HlslCompatibilityReason.EditorRecovery && Analysis.Status != GuardedAnalysisStatus.Incomplete)
            { return Array.Empty<ComposedHlsl>(); }
            if (reason == HlslCompatibilityReason.UnsupportedAnalysis && Analysis.Status != GuardedAnalysisStatus.Unsupported)
            { return Array.Empty<ComposedHlsl>(); }
            if (Analysis.Status == GuardedAnalysisStatus.BudgetExceeded || Analysis.Status == GuardedAnalysisStatus.DependencyFailure || Analysis.Status == GuardedAnalysisStatus.ConditionalFailure)
            { return Array.Empty<ComposedHlsl>(); }
            if (CompatibilityAttempted) { return compatibility!; }
            // Build entirely before committing cache state, so cancellation cannot poison it.
            var legacy = PreprocessedEntry.Build(segments, uri, provider, configuration, cancellation, snapshot, effectiveInitialMacros);
            var views = new List<ComposedHlsl>();
            if (legacy.Limitations.Count == 0)
            { foreach (var candidate in legacy.Candidates) { views.Add(ComposedHlsl.Create(candidate, snapshot, uri, host, cancellation)); } }
            cancellation.ThrowIfCancellationRequested();
            compatibility = views; CompatibilityLimitations = legacy.Limitations; CompatibilityAttempted = true;
            return views.AsReadOnly();
        }
    }
}
