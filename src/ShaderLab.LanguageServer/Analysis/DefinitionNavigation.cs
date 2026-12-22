using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Preprocessing;
using ShaderLab.Semantics;
using ShaderLab.Text;

namespace ShaderLab.LanguageServer.Analysis
{
    public enum DefinitionNavigationStatus { PartialKnown, NoCertifiedLocation, BudgetExceeded }
    public sealed class ConditionalDefinitionLocation
    {
        internal ConditionalDefinitionLocation(Location location, PresenceCondition condition, string instance)
        { Location = location; Condition = condition; IncludeInstance = instance; }
        public Location Location { get; }
        public PresenceCondition Condition { get; }
        public string IncludeInstance { get; }
    }
    public sealed class DefinitionNavigationResult
    {
        internal DefinitionNavigationResult(DefinitionNavigationStatus status, PresenceCondition requested, PresenceCondition gap, IReadOnlyList<ConditionalDefinitionLocation> candidates, int work)
        { Status = status; RequestedDomain = requested; GapDomain = gap; Candidates = candidates; Work = work; }
        public DefinitionNavigationStatus Status { get; }
        public PresenceCondition RequestedDomain { get; }
        public PresenceCondition GapDomain { get; }
        public IReadOnlyList<ConditionalDefinitionLocation> Candidates { get; }
        public int Work { get; }
        public List<Location> Locations => Candidates.Select(c => c.Location).DistinctBy(l => (l.Uri, l.Range.Start.Line, l.Range.Start.Character, l.Range.End.Line, l.Range.End.Character)).ToList();
    }
    // Only definitions consume this result. No semantic completeness or NoBinding claim.
    public static class DefinitionNavigation
    {
        public static DefinitionNavigationResult Query(RoutedHlslEntry route, string uri, int offset, CancellationToken cancellation = default)
        { return QueryCore(route, uri, offset, cancellation, 100000); }
        internal static DefinitionNavigationResult QueryCore(RoutedHlslEntry route, string uri, int offset, CancellationToken cancellation, int maximumWork)
        {
            var input = route.Preprocessing; var arena = route.Conditions; int work = 0;
            var result = new List<ConditionalDefinitionLocation>();
            void Tick() { cancellation.ThrowIfCancellationRequested(); if (++work > maximumWork) { throw new GuardedQueryBudgetException("Definition navigation work budget exceeded."); } }
            bool Identifier(string text)
            {
                if (text.Length == 0 || !(char.IsLetter(text[0]) || text[0] == '_')) { return false; }
                foreach (char character in text) { Tick(); if (!(char.IsLetterOrDigit(character) || character == '_')) { return false; } }
                return true;
            }
            bool Certify(PresenceCondition condition)
            {
                Tick();
                return arena.IsSatisfiable(condition, cancellation, 32, Tick) == true &&
                    arena.IsSatisfiable(arena.And(condition, arena.Not(input.CleanDomain)), cancellation, 32, Tick) == false;
            }
            void Add(string sourceUri, TextSpan span, PresenceCondition condition, string instance)
            {
                Tick(); if (!Certify(condition)) { return; }
                if (result.Count >= 128) { throw new GuardedQueryBudgetException("Definition navigation candidate budget exceeded."); }
                var source = route.PhysicalSource(sourceUri);
                if (source == null || span.End > source.Length) { return; }
                result.Add(new ConditionalDefinitionLocation(new Location { Uri = sourceUri, Range = LspRange.From(source, span) }, condition, instance));
            }
            DefinitionNavigationResult Finish(DefinitionNavigationStatus status) => new DefinitionNavigationResult(status, arena.True, arena.Not(input.CleanDomain), result.AsReadOnly(), work);
            try
            {
                Tick();
                if (input.Status == GuardedAnalysisStatus.BudgetExceeded) { return Finish(DefinitionNavigationStatus.BudgetExceeded); }
                // Accepted entries retain the existing semantic feature path unchanged.
                // Raw macro spelling navigation is deferred: only actual expansion-event
                // provenance can certify uses suppressed by generated invocation contexts.
                if (!route.Span.Contains(offset) || (input.Status != GuardedAnalysisStatus.DependencyFailure && input.Status != GuardedAnalysisStatus.ConditionalFailure) || !input.HasDefinitionProjection)
                { return Finish(DefinitionNavigationStatus.NoCertifiedLocation); }
                var projection = route.DefinitionProjection(cancellation);
                if (projection == null || projection.Status != GuardedAnalysisStatus.Accepted)
                { return Finish(projection?.Status == GuardedAnalysisStatus.BudgetExceeded ? DefinitionNavigationStatus.BudgetExceeded : DefinitionNavigationStatus.NoCertifiedLocation); }
                // Narrow direct-identifier lookup only: contextual members/calls with unknown
                // ownership never become same-name globals. All traversal shares Tick.
                foreach (var region in projection.Regions)
                {
                    Tick();
                    foreach (var mapped in region.Composition.Map)
                    {
                        Tick(); var token = mapped.Origin;
                        if (token.Uri != uri || token.Origins.Count != 0 || token.SourceParts.Count != 1 || token.Span.Start > offset || offset >= token.Span.End || !Identifier(token.Text)) { continue; }
                        HlslBinding? binding = null;
                        foreach (var candidate in region.Composition.Semantics.Bindings) { Tick(); if (candidate.Span.Start == mapped.Span.Start) { binding = candidate; break; } }
                        if (binding == null) { continue; }
                        if (binding.Reason == "Unknown owner or member") { continue; }
                        foreach (var symbol in binding.Candidates)
                        {
                            Tick(); var original = region.Composition.Original(symbol.Declaration, Tick);
                            if (original.HasValue) { Add(original.Value.Uri, original.Value.Span, region.Condition, region.IncludeInstance); }
                        }
                        bool local = false;
                        foreach (var symbol in binding.Candidates) { Tick(); if (!ReferenceEquals(symbol.Scope, region.Composition.Semantics.RootScope)) { local = true; } }
                        if (local || binding.Candidates.Count == 0 && binding.Reason != "Unresolved name" && binding.Reason != "Unresolved type") { continue; }
                        foreach (var declaration in projection.Regions)
                        {
                            Tick(); if (declaration.Ordinal >= region.Ordinal) { continue; }
                            foreach (var symbol in declaration.Composition.Semantics.RootScope.Symbols)
                            {
                                Tick(); if (symbol.Name != binding.Name || binding.Reason == "Unresolved type" && symbol.Kind != HlslSymbolKind.Structure) { continue; }
                                var condition = arena.And(region.Condition, declaration.Condition);
                                var original = declaration.Composition.Original(symbol.Declaration, Tick);
                                if (original.HasValue) { Add(original.Value.Uri, original.Value.Span, condition, declaration.IncludeInstance); }
                            }
                        }
                    }
                }
                return Finish(result.Count != 0 ? DefinitionNavigationStatus.PartialKnown : DefinitionNavigationStatus.NoCertifiedLocation);
            }
            catch (GuardedQueryBudgetException) { result.Clear(); return Finish(DefinitionNavigationStatus.BudgetExceeded); }
            catch (GuardedAnalysisException error) when (error.Status == GuardedAnalysisStatus.BudgetExceeded) { result.Clear(); return Finish(DefinitionNavigationStatus.BudgetExceeded); }
        }
    }
}
