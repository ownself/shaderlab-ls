using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer.Analysis
{
    // Every binding is confirmed in its own actual consumer. Source equality below is a
    // query projection across independently confirmed targets, never a merged symbol owner.
    internal sealed record ReferenceSource(string Uri, TextSnapshot Source, TextSpan Span);
    internal sealed record RoutedReferencePosting(IndexContextIdentity Context, HlslSymbol Symbol,
        ComposedHlsl Composition, ReferenceSource Target, ReferenceSource Site, bool Declaration, bool Local);

    internal static class RoutedReferencePostings
    {
        internal static IEnumerable<RoutedReferencePosting> Build(WorkspaceFile file, DocumentAnalysis analysis,
            WorkspaceFileProvider provider, IncludeConfiguration configuration, DependencySnapshot dependencies,
            Action<IndexCoverageGap> gap, CancellationToken token, int maximumTokens = WorkspaceReferenceIndex.MaximumTokens,
            Action<string, double>? measure = null, int? programIndex = null, int maximumCallSiteWork = 20000, ReferenceRejectionDetails? rejectionDetails = null,
            int maximumProgramParseTokens = GuardedDeclarations.MaximumProgramParseTokens, string? candidateName = null)
        {
            if (analysis.Limitation != null || analysis.Parse?.Diagnostics.Count > 0 || analysis.Hlsl?.Diagnostics.Count > 0)
            { gap(IndexCoverageGap.Unsupported); }
            var entries = new List<(object Program, IEnumerable<HlslSource> Segments)>();
            if (analysis.Hlsl != null) { entries.Add((analysis.Hlsl, new[] { analysis.Hlsl.Lex.Source })); }
            foreach (var plan in analysis.EntryPlans)
            { entries.Add((plan.Program, plan.Segments.Select(s => HlslSource.FromEmbedded(file.Snapshot, s)))); }
            foreach (var entry in entries.Where((_, index) => programIndex == null || index == programIndex))
            {
                token.ThrowIfCancellationRequested();
                var stageClock = System.Diagnostics.Stopwatch.StartNew();
                var guarded = GuardedEntry.BuildSegments(entry.Segments, file.Uri, provider, configuration, token, dependencies);
                measure?.Invoke("preprocessingMs", stageClock.Elapsed.TotalMilliseconds);
                if (guarded.Preprocessing.Status != GuardedAnalysisStatus.Accepted)
                {
                    foreach (var failure in guarded.Preprocessing.Failures.Take(16)) { rejectionDetails?.Add(failure); }
                    rejectionDetails?.Add("preprocessing", guarded.Preprocessing.Status + ": " + string.Join("; ", guarded.Preprocessing.Limitations.Take(3)));
                    gap(guarded.Preprocessing.Status == GuardedAnalysisStatus.BudgetExceeded ? IndexCoverageGap.BudgetExceeded :
                        guarded.Preprocessing.Status == GuardedAnalysisStatus.DependencyFailure ? IndexCoverageGap.UnknownDependency : IndexCoverageGap.Unsupported);
                    continue;
                }
                stageClock.Restart();
                var declarations = GuardedDeclarations.BuildStructuralCore(guarded.Preprocessing, dependencies, file.Uri, file.Snapshot, token,
                    maximumProgramParseTokens, maximumCallSiteWork: maximumCallSiteWork, maximumCompletionSiteWork: 20000);
                measure?.Invoke("structureAndBindingMs", stageClock.Elapsed.TotalMilliseconds);
                stageClock.Restart();
                if (declarations.Status != GuardedAnalysisStatus.Accepted)
                { foreach (var detail in declarations.RejectionDetails) { rejectionDetails?.Add(detail); } rejectionDetails?.Add("structureAndBinding", declarations.Status + ": " + string.Join("; ", declarations.Limitations.Take(3))); gap(declarations.Status == GuardedAnalysisStatus.BudgetExceeded ? IndexCoverageGap.BudgetExceeded : IndexCoverageGap.Unsupported); continue; }
                var identity = new IndexContextIdentity(analysis.Document, entry.Program, guarded, configuration);
                int work = 0;
                // Member compositions are not reference-indexed yet; never certify their absence
                // from the entry merely because the structure shell is a separate region.
                if (declarations.Members.Count != 0) { gap(IndexCoverageGap.Unsupported); }
                foreach (var composition in declarations.Regions.Select(r => r.Composition)
                    .Concat(declarations.Members.Select(m => m.Composition)).Distinct())
                { if (!HasClosedReferenceSyntax(composition.Semantics.Parse.Root, token)) { gap(IndexCoverageGap.Unsupported); } }
                foreach (var region in declarations.Regions)
                {
                    foreach (var symbol in region.Composition.Semantics.Symbols)
                    {
                        token.ThrowIfCancellationRequested();
                        var original = Original(region.Composition, symbol.Declaration);
                        if (original == null) { gap(IndexCoverageGap.Unsupported); continue; }
                        // A declaration is a target only in a definitely active context. Unknown is not false.
                        if (guarded.Preprocessing.Conditions.IsSatisfiable(guarded.Preprocessing.Conditions.Not(region.Condition), token, 32) != false)
                        { gap(IndexCoverageGap.Unsupported); continue; }
                        yield return new RoutedReferencePosting(identity, symbol, region.Composition, original, original, true,
                            !ReferenceEquals(symbol.Scope, region.Composition.Semantics.RootScope));
                    }
                }
                int scannedBindings = 0;

                foreach (var region in declarations.Regions)
                {
                    // Initializer syntax continuation does not supply call-signature proof.
                    // Until that proof is available, exclude function uses within lists,
                    // rather than accepting the ordinary binder's name-only resolution.
                    var initializerNames = new HashSet<TextSpan>();
                    var pendingNodes = new Stack<(HlslNode Node, bool Initializer)>();
                    pendingNodes.Push((region.Composition.Semantics.Parse.Root, false));
                    int initializerWork = 0;
                    while (pendingNodes.Count != 0)
                    {
                        token.ThrowIfCancellationRequested();
                        if (++initializerWork > maximumTokens) { rejectionDetails?.Add("postings", "Initializer syntax scan cap exceeded: limit=" + maximumTokens); gap(IndexCoverageGap.BudgetExceeded); yield break; }
                        var item = pendingNodes.Pop();
                        bool inside = item.Initializer || item.Node.Kind == HlslNodeKind.InitializerExpression;
                        if (inside && item.Node.Kind == HlslNodeKind.NameExpression) { initializerNames.Add(item.Node.Span); }
                        foreach (var child in item.Node.Elements.OfType<HlslNode>()) { pendingNodes.Push((child, inside)); }
                    }
                    foreach (var binding in region.Composition.Semantics.Bindings)
                    {
                        token.ThrowIfCancellationRequested();
                        if (++scannedBindings > maximumProgramParseTokens) { rejectionDetails?.Add("postings", "Binding candidate scan cap exceeded: limit=" + maximumProgramParseTokens); gap(IndexCoverageGap.BudgetExceeded); yield break; }
                        if (candidateName != null && binding.Name != candidateName) { continue; }
                        if (++work > 512) { rejectionDetails?.Add("postings", "Binding proof cap exceeded: limit=512; remaining uses unexamined."); gap(IndexCoverageGap.BudgetExceeded); yield break; }
                        var original = Original(region.Composition, binding.Span);
                        if (original == null) { rejectionDetails?.Add("postings", "Macro-expanded or nonphysical binding has no strict original site; coverage is Partial."); gap(IndexCoverageGap.Unsupported); continue; }
                        var query = GuardedLookup.Query(declarations, guarded.Preprocessing.Conditions, original.Uri, original.Span.Start, token);
                        var candidates = query.Candidates;
                        if (query.Status == GuardedQueryStatus.Resolved)
                        {
                            int? argumentCount = null;
                            try { argumentCount = GuardedReferenceArity.Count(region.Composition, binding.Span, token); }
                            catch (GuardedQueryBudgetException)
                            { gap(IndexCoverageGap.BudgetExceeded); rejectionDetails?.Add("referenceArity", "Syntax work budget exceeded; binding not published."); continue; }
                            if (argumentCount.HasValue)
                            {
                                var filtered = candidates.Where(c => GuardedReferenceArity.Keep(c, argumentCount.Value)).ToArray();
                                // Eliminating known-incompatible competitors must not manufacture
                                // positive call proof for a lone incomplete/unknown signature.
                                if (filtered.Length == 1 && filtered.Length < candidates.Count &&
                                    filtered[0].Symbol.Kind == HlslSymbolKind.Function && filtered[0].Symbol.FunctionSignature?.IsComplete != true)
                                { gap(IndexCoverageGap.Unsupported); rejectionDetails?.Add("referenceArity", "Remaining signature is incomplete; no call proof published."); continue; }
                                candidates = filtered;
                                if (candidates.Count > 1)
                                {
                                    try { candidates = GuardedReferenceArity.Rank(declarations, guarded.Preprocessing.Conditions, region, binding.Span, candidates, token) ?? candidates; }
                                    catch (GuardedQueryBudgetException)
                                    { gap(IndexCoverageGap.BudgetExceeded); rejectionDetails?.Add("referenceRanking", "Numeric proof budget exceeded; binding not published."); continue; }
                                }
                            }
                        }
                        if (query.Status != GuardedQueryStatus.Resolved || candidates.Count != 1)
                        {
                            if (candidateName != null)
                            {
                                rejectionDetails?.Add(new GuardedRejectionDetail("bindingProof", "Query-matching binding rejected: status=" + query.Status +
                                    ", candidates=" + candidates.Count + ", unfilteredCandidates=" + query.Candidates.Count + ", region=" + region.Ordinal,
                                    original.Uri, original.Span));
                            }
                            gap(query.Status == GuardedQueryStatus.BudgetExceeded ? IndexCoverageGap.BudgetExceeded : IndexCoverageGap.Unsupported); continue;
                        }
                        var candidate = candidates[0];
                        if (candidate.Symbol.Kind == HlslSymbolKind.Function && initializerNames.Contains(binding.Span))
                        {
                            if (candidateName != null) { rejectionDetails?.Add(new GuardedRejectionDetail("bindingProof", "Query-matching function binding excluded: braceInitializer=true", original.Uri, original.Span)); }
                            gap(IndexCoverageGap.Unsupported); continue;
                        }
                        if (guarded.Preprocessing.Conditions.IsSatisfiable(guarded.Preprocessing.Conditions.Not(candidate.Condition), token, 32) != false)
                        {
                            if (candidateName != null) { rejectionDetails?.Add(new GuardedRejectionDetail("bindingProof", "Query-matching binding rejected: candidateNotDefinitelyActive=true, candidates=1", original.Uri, original.Span)); }
                            gap(IndexCoverageGap.Unsupported); continue;
                        }
                        var target = Original(candidate.Composition, candidate.Symbol.Declaration);
                        if (target == null)
                        {
                            if (candidateName != null) { rejectionDetails?.Add(new GuardedRejectionDetail("bindingProof", "Query-matching binding rejected: targetPhysicalMapping=false, candidates=1", original.Uri, original.Span)); }
                            gap(IndexCoverageGap.Unsupported); continue;
                        }
                        yield return new RoutedReferencePosting(identity, candidate.Symbol, candidate.Composition, target, original, false,
                            !ReferenceEquals(candidate.Symbol.Scope, candidate.Composition.Semantics.RootScope));
                    }
                }
                measure?.Invoke("postingsMs", stageClock.Elapsed.TotalMilliseconds);
            }
        }
        // Positive syntax universe: unlisted/new parser node kinds cannot silently acquire
        // complete coverage. Raw annotation/attribute/type arguments are not binder expressions.
        private static bool HasClosedReferenceSyntax(HlslNode root, CancellationToken token)
        {
            var pending = new Stack<HlslNode>(); pending.Push(root);
            while (pending.Count != 0)
            {
                token.ThrowIfCancellationRequested(); var node = pending.Pop();
                switch (node.Kind)
                {
                    case HlslNodeKind.CompilationUnit:
                    case HlslNodeKind.Declaration:
                    case HlslNodeKind.Declarator:
                    case HlslNodeKind.Parameter:
                    case HlslNodeKind.Function:
                    case HlslNodeKind.Block:
                    case HlslNodeKind.EmptyStatement:
                    case HlslNodeKind.ExpressionStatement:
                    case HlslNodeKind.ReturnStatement:
                    case HlslNodeKind.IfStatement:
                    case HlslNodeKind.ForStatement:
                    case HlslNodeKind.WhileStatement:
                    case HlslNodeKind.DoStatement:
                    case HlslNodeKind.SwitchStatement:
                    case HlslNodeKind.CaseLabel:
                    case HlslNodeKind.NameExpression:
                    case HlslNodeKind.LiteralExpression:
                    case HlslNodeKind.UnaryExpression:
                    case HlslNodeKind.BinaryExpression:
                    case HlslNodeKind.AssignmentExpression:
                    case HlslNodeKind.ConditionalExpression:
                    case HlslNodeKind.ParenthesizedExpression:
                    case HlslNodeKind.CastExpression:
                    case HlslNodeKind.InitializerExpression:
                        break;
                    case HlslNodeKind.Type:
                        if (node.Elements.OfType<HlslToken>().Any(t => t.Text == "<" || t.Text == ">" || t.Text == ">>")) { return false; }
                        break;
                    case HlslNodeKind.JumpStatement:
                        if (node.Elements.OfType<HlslToken>().Any(t => t.Text != "break" && t.Text != "continue" && t.Text != "discard" && t.Text != ";")) { return false; }
                        break;
                    default: return false;
                }
                foreach (var child in node.Elements.OfType<HlslNode>()) { pending.Push(child); }
            }
            return true;
        }
        private static ReferenceSource? Original(ComposedHlsl composition, TextSpan span)
        {
            var map = composition.Map.FirstOrDefault(m => m.Span.Equals(span));
            if (map.Origin == null || map.Origin.Origins.Count != 0 || map.Origin.SourceParts.Count != 1 ||
                map.Origin.Span.Length != span.Length) { return null; }
            var original = composition.Original(span);
            if (!original.HasValue || original.Value.Source.Text.Substring(original.Value.Span.Start, original.Value.Span.Length) != map.Origin.Text)
            { return null; }
            return new ReferenceSource(original.Value.Uri, original.Value.Source, original.Value.Span);
        }
    }
}
