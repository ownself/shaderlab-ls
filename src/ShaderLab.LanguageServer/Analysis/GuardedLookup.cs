using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.LanguageServer.Analysis
{
    public enum GuardedQueryStatus { Resolved, NoBinding, UnsupportedContext, UnknownContext, BudgetExceeded }
    public sealed class GuardedQueryResult
    {
        internal GuardedQueryResult(GuardedQueryStatus status, IReadOnlyList<GuardedLookupCandidate> candidates, string? limitation = null, bool truncated = false)
        { Status = status; Candidates = candidates; Limitation = limitation; Truncated = truncated; }
        public GuardedQueryStatus Status { get; }
        public IReadOnlyList<GuardedLookupCandidate> Candidates { get; }
        public string? Limitation { get; }
        public bool Truncated { get; }
    }
    public sealed class GuardedQueryBudgetException : Exception
    {
        public GuardedQueryBudgetException(string message) : base(message) { }
    }
    public sealed class GuardedLookupCandidate
    {
        internal GuardedLookupCandidate(PresenceCondition condition, HlslSymbol symbol, ComposedHlsl composition)
        { Condition = condition; Symbol = symbol; Composition = composition; }
        public PresenceCondition Condition { get; }
        public HlslSymbol Symbol { get; }
        public ComposedHlsl Composition { get; }
    }
    /// <summary>Direct lexical names only. Member and cross-region type resolution remain separate.</summary>
    public static class GuardedLookup
    {
        private static bool ResolveSimpleMember(GuardedDeclarations entry, PresenceConditions conditions, GuardedRegionAnalysis region, HlslBinding binding, Action tick, Action<PresenceCondition, HlslSymbol, ComposedHlsl> add, CancellationToken cancellation, string? prefix = null)
        {
            HlslNode? member = null;
            var pending = new Stack<HlslNode>(); pending.Push(region.Composition.Semantics.Parse.Root);
            while (pending.Count != 0)
            {
                tick(); var node = pending.Pop();
                if (node.Kind == HlslNodeKind.MemberExpression && node.Elements.OfType<HlslToken>().Any(t => t.Span.Equals(binding.Span))) { member = node; break; }
                foreach (var child in node.Elements.OfType<HlslNode>()) { tick(); pending.Push(child); }
            }
            return ResolveMemberExpression(entry, conditions, region, member, binding.Name, tick, add, cancellation, prefix);
        }
        private static bool ResolveMemberExpression(GuardedDeclarations entry, PresenceConditions conditions, GuardedRegionAnalysis region, HlslNode? member, string name, Action tick, Action<PresenceCondition, HlslSymbol, ComposedHlsl> add, CancellationToken cancellation, string? prefix)
        {
            var owner = member?.Elements.OfType<HlslNode>().FirstOrDefault();
            if (owner == null || owner.Kind != HlslNodeKind.NameExpression) { return false; }
            HlslBinding? ownerBinding = null;
            foreach (var candidate in region.Composition.Semantics.Bindings)
            { tick(); if (candidate.Span.Start == owner.Span.Start) { ownerBinding = candidate; break; } }
            if (ownerBinding == null) { return false; }
            var owners = new List<GuardedLookupCandidate>();
            foreach (var symbol in ownerBinding.Candidates) { tick(); owners.Add(new GuardedLookupCandidate(region.Condition, symbol, region.Composition)); }
            if (owners.Count == 0 && ownerBinding.Reason == "Unresolved name")
            {
                foreach (var previous in entry.Regions)
                {
                    tick(); if (previous.Ordinal >= region.Ordinal) { continue; }
                    foreach (var symbol in previous.Composition.Semantics.RootScope.Symbols)
                    {
                        tick(); if (symbol.Name == ownerBinding.Name && symbol.Kind == HlslSymbolKind.Variable)
                        { owners.Add(new GuardedLookupCandidate(conditions.And(region.Condition, previous.Condition), symbol, previous.Composition)); }
                    }
                }
            }
            if (owners.Count == 0) { return false; }
            var receiverCoverage = conditions.False;
            foreach (var receiver in owners)
            { tick(); receiverCoverage = conditions.Or(receiverCoverage, receiver.Condition); }
            if (conditions.IsSatisfiable(conditions.And(region.Condition, conditions.Not(receiverCoverage)), cancellation, 32) != false) { return false; }
            foreach (var receiver in owners)
            {
                tick();
                if (conditions.IsSatisfiable(receiver.Condition, cancellation, 32) == false) { continue; }
                if (receiver.Symbol.Type.Kind != HlslTypeKind.Unknown) { return false; }
                GuardedRegionAnalysis? receiverRegion = null;
                foreach (var candidate in entry.Regions)
                { tick(); if (ReferenceEquals(candidate.Composition, receiver.Composition)) { receiverRegion = candidate; break; } }
                if (receiverRegion == null) { return false; }
                var slot = entry.DeclaredTypes?.Resolve(receiver.Composition, receiver.Symbol, receiverRegion.Ordinal,
                    receiverRegion.IncludeInstance, receiver.Condition, tick, cancellation);
                if (slot == null) { return false; }
                foreach (var edge in slot.Edges)
                {
                    foreach (var field in entry.Members)
                    {
                        tick(); if (field.Container != edge.Target.Container || (prefix == null ? field.Symbol.Name != name : !field.Symbol.Name.StartsWith(prefix, StringComparison.Ordinal))) { continue; }
                        var active = conditions.And(edge.Condition, field.Condition);
                        if (conditions.IsSatisfiable(active, cancellation, 32) != false) { add(active, field.Symbol, field.Composition); }
                    }
                }
            }
            return true;
        }
        internal static GuardedQueryResult CompleteMissingMember(MissingMemberCompletionData data, PresenceConditions conditions, string uri, int offset, CancellationToken cancellation)
        {
            var result = new List<GuardedLookupCandidate>(); int work = 0;
            void Tick() { cancellation.ThrowIfCancellationRequested(); if (++work > 100000) { throw new GuardedQueryBudgetException("Missing member query budget exceeded."); } }
            void Add(PresenceCondition active, HlslSymbol symbol, ComposedHlsl composition)
            { Tick(); if (result.Count >= 512) { throw new GuardedQueryBudgetException("Missing member candidate budget exceeded."); } result.Add(new GuardedLookupCandidate(active, symbol, composition)); }
            try
            {
                bool found = false;
                foreach (var region in data.Declarations.Regions)
                {
                    Tick();
                    foreach (var mapped in region.Composition.Map)
                    {
                        Tick(); var token = mapped.Origin;
                        if (token.Uri != uri || token.Span.Start > offset - 1 || offset - 1 >= token.Span.End) { continue; }
                        if (token.Text != "." || token.Span.Length != 1 || token.Span.End != offset || token.Origins.Count != 0 || token.SourceParts.Count != 1
                            || !ReferenceEquals(region.Composition, data.Composition) || !mapped.Span.Equals(((HlslToken)data.Site.Elements[1]).Span))
                        { return new GuardedQueryResult(GuardedQueryStatus.UnsupportedContext, System.Array.Empty<GuardedLookupCandidate>()); }
                        found = true;
                        if (!ResolveMemberExpression(data.Declarations, conditions, region, data.Site, "", Tick, Add, cancellation, ""))
                        { return new GuardedQueryResult(GuardedQueryStatus.UnsupportedContext, System.Array.Empty<GuardedLookupCandidate>()); }
                    }
                }
                return new GuardedQueryResult(!found ? GuardedQueryStatus.UnsupportedContext : result.Count == 0 ? GuardedQueryStatus.NoBinding : GuardedQueryStatus.Resolved, result);
            }
            catch (GuardedQueryBudgetException error)
            { return new GuardedQueryResult(GuardedQueryStatus.BudgetExceeded, System.Array.Empty<GuardedLookupCandidate>(), error.Message); }
        }
        public static GuardedQueryResult CompleteMembers(GuardedDeclarations entry, PresenceConditions conditions, string uri, int offset, string prefix, CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            // An empty prefix is supported only at an existing member identifier's start.
            // Missing syntax is not reconstructed here.
            // A nonempty prefix belongs to the token immediately before the cursor.
            // Half-open hits at that position exclude adjacent punctuation, while still
            // retaining every expansion of the same original source token.
            if (offset <= 0) { return new GuardedQueryResult(GuardedQueryStatus.UnsupportedContext, Array.Empty<GuardedLookupCandidate>()); }
            var result = new List<GuardedLookupCandidate>(); var seenNames = new HashSet<string>(StringComparer.Ordinal);
            int work = 0; bool mappedContext = false; bool truncated = false;
            void Tick() { cancellation.ThrowIfCancellationRequested(); if (++work > 100000) { throw new GuardedQueryBudgetException("Guarded member completion work budget exceeded."); } }
            void Add(PresenceCondition active, HlslSymbol symbol, ComposedHlsl composition)
            {
                Tick();
                if (truncated) { return; }
                if (!seenNames.Contains(symbol.Name) && seenNames.Count >= 512 || result.Count >= 2048) { truncated = true; return; }
                seenNames.Add(symbol.Name);
                result.Add(new GuardedLookupCandidate(active, symbol, composition));
            }
            try
            {
                var call = GuardedCallMembers.Complete(entry, conditions, uri, offset, prefix, cancellation, new GuardedCallBudget(cancellation));
                if (call != null) { return call; }
                if (entry.Limitations.Count != 0) { return new GuardedQueryResult(GuardedQueryStatus.UnsupportedContext, result); }
                foreach (var region in entry.Regions)
                {
                    if (truncated) { break; }
                    Tick();
                    foreach (int mapped in region.Composition.Offsets(uri, prefix.Length == 0 ? offset : offset - 1))
                    {
                        if (truncated) { break; }
                        HlslBinding? use = null;
                        foreach (var binding in region.Composition.Semantics.Bindings)
                        { Tick(); if (binding.Span.Start <= mapped && mapped < binding.Span.End && binding.Reason == "Unknown owner or member") { use = binding; break; } }
                        if (use == null) { return new GuardedQueryResult(GuardedQueryStatus.UnsupportedContext, Array.Empty<GuardedLookupCandidate>()); }
                        if (prefix.Length == 0 && (mapped != use.Span.Start || region.Composition.Semantics.Parse.Lex.Tokens.LastOrDefault(t => t.Kind != HlslTokenKind.EndOfFile && t.Span.End <= mapped)?.Text != "."))
                        { return new GuardedQueryResult(GuardedQueryStatus.UnsupportedContext, Array.Empty<GuardedLookupCandidate>()); }
                        mappedContext = true;
                        if (!ResolveSimpleMember(entry, conditions, region, use, Tick, Add, cancellation, prefix))
                        { return new GuardedQueryResult(GuardedQueryStatus.UnsupportedContext, Array.Empty<GuardedLookupCandidate>()); }
                    }
                }
                return new GuardedQueryResult(!mappedContext ? GuardedQueryStatus.UnsupportedContext : result.Count == 0 ? GuardedQueryStatus.NoBinding : GuardedQueryStatus.Resolved, result.AsReadOnly(), truncated: truncated);
            }
            catch (GuardedQueryBudgetException error)
            { return new GuardedQueryResult(GuardedQueryStatus.BudgetExceeded, Array.Empty<GuardedLookupCandidate>(), error.Message); }
        }
        public static GuardedQueryResult QueryNames(GuardedDeclarations entry, PresenceConditions conditions, string uri, int offset, string prefix, CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            if (entry.Limitations.Count != 0) { return new GuardedQueryResult(GuardedQueryStatus.UnsupportedContext, Array.Empty<GuardedLookupCandidate>()); }
            if (!entry.Regions.Any(r => r.Composition.Offsets(uri, offset, cursor: true).Any()))
            { return new GuardedQueryResult(GuardedQueryStatus.UnsupportedContext, Array.Empty<GuardedLookupCandidate>()); }
            try
            {
                var candidates = CompleteNamesCore(entry, conditions, uri, offset, prefix, out bool truncated, cancellation);
                return new GuardedQueryResult(candidates.Count == 0 ? GuardedQueryStatus.NoBinding : GuardedQueryStatus.Resolved, candidates, truncated: truncated);
            }
            catch (GuardedQueryBudgetException error)
            { return new GuardedQueryResult(GuardedQueryStatus.BudgetExceeded, Array.Empty<GuardedLookupCandidate>(), error.Message); }
        }
        public static IReadOnlyList<GuardedLookupCandidate> CompleteNames(GuardedDeclarations entry, PresenceConditions conditions, string uri, int offset, string prefix, CancellationToken cancellation = default)
            => CompleteNamesCore(entry, conditions, uri, offset, prefix, out _, cancellation);

        internal static IReadOnlyList<GuardedLookupCandidate> CompleteNamesCore(GuardedDeclarations entry, PresenceConditions conditions, string uri, int offset, string prefix, out bool truncated, CancellationToken cancellation = default)
        {
            var result = new List<GuardedLookupCandidate>(); var seenNames = new HashSet<string>(StringComparer.Ordinal);
            int work = 0; bool isTruncated = false;
            void Tick() { cancellation.ThrowIfCancellationRequested(); if (++work > 100000) { throw new GuardedQueryBudgetException("Guarded completion work budget exceeded."); } }
            void Add(PresenceCondition active, HlslSymbol symbol, ComposedHlsl composition)
            {
                Tick(); if (isTruncated || !symbol.Name.StartsWith(prefix, StringComparison.Ordinal)) { return; }
                if (conditions.IsSatisfiable(active, cancellation, 32) == false) { return; }
                if (!seenNames.Contains(symbol.Name) && seenNames.Count >= 512 || result.Count >= 2048) { isTruncated = true; return; }
                seenNames.Add(symbol.Name);
                result.Add(new GuardedLookupCandidate(active, symbol, composition));
            }
            if (entry.Limitations.Count != 0) { truncated = false; return result.AsReadOnly(); }
            foreach (var region in entry.Regions)
            {
                if (isTruncated) { break; }
                Tick();
                foreach (int mapped in region.Composition.Offsets(uri, offset, cursor: true))
                {
                    if (isTruncated) { break; }
                    var semantic = region.Composition.Semantics; var scope = semantic.RootScope;
                    bool moved;
                    do
                    {
                        moved = false;
                        foreach (var child in scope.Children)
                        {
                            Tick();
                            if (child.Span.Start <= mapped && (mapped < child.Span.End || mapped == child.Span.End && !child.IsClosed) && !semantic.Symbols.Any(s => ReferenceEquals(s.Members, child)))
                            { scope = child; moved = true; break; }
                        }
                    } while (moved);
                    var hidden = new HashSet<string>(StringComparer.Ordinal);
                    for (HlslScope? current = scope; current != null && !isTruncated; current = current.Parent)
                    {
                        var level = new List<HlslSymbol>();
                        foreach (var symbol in current.Symbols)
                        {
                            if (isTruncated) { break; }
                            Tick();
                            if (symbol.Declaration.Start < mapped || symbol.Kind == HlslSymbolKind.Function || symbol.Kind == HlslSymbolKind.Structure)
                            { if (!hidden.Contains(symbol.Name)) { Add(region.Condition, symbol, region.Composition); level.Add(symbol); } }
                        }
                        // This region has no internal conditional syntax: its whole condition
                        // guards these lexical symbols. Only nearer scopes hide entry roots.
                        if (!ReferenceEquals(current, semantic.RootScope)) { foreach (var symbol in level) { hidden.Add(symbol.Name); } }
                    }
                    foreach (var previous in entry.Regions)
                    {
                        if (isTruncated) { break; }
                        Tick(); if (previous.Ordinal >= region.Ordinal) { continue; }
                        foreach (var symbol in previous.Composition.Semantics.RootScope.Symbols)
                        {
                            if (isTruncated) { break; }
                            Tick(); if (!hidden.Contains(symbol.Name)) { Add(conditions.And(region.Condition, previous.Condition), symbol, previous.Composition); }
                        }
                    }
                }
            }
            truncated = isTruncated;
            return result.AsReadOnly();
        }
        public static GuardedQueryResult Query(GuardedDeclarations entry, PresenceConditions conditions, string uri, int offset, CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            if (entry.Status == GuardedAnalysisStatus.BudgetExceeded) { return new GuardedQueryResult(GuardedQueryStatus.BudgetExceeded, Array.Empty<GuardedLookupCandidate>()); }
            if (entry.Status == GuardedAnalysisStatus.DependencyFailure || entry.Status == GuardedAnalysisStatus.ConditionalFailure || entry.Status == GuardedAnalysisStatus.Incomplete)
            { return new GuardedQueryResult(GuardedQueryStatus.UnknownContext, Array.Empty<GuardedLookupCandidate>()); }
            if (entry.Limitations.Count != 0) { return new GuardedQueryResult(GuardedQueryStatus.UnsupportedContext, Array.Empty<GuardedLookupCandidate>(), string.Join("; ", entry.Limitations.Take(8))); }
            return QueryCore(entry, conditions, uri, offset, cancellation, new GuardedCallBudget(cancellation));
        }
        internal static GuardedQueryResult QueryCore(GuardedDeclarations entry, PresenceConditions conditions, string uri, int offset, CancellationToken cancellation, GuardedCallBudget budget)
        {
            try
            {
                var call = GuardedCallMembers.Query(entry, conditions, uri, offset, cancellation, budget);
                if (call != null) { return call; }
                var supportedMembers = new HashSet<(ComposedHlsl, int, int)>();
                var candidates = ResolveCore(entry, conditions, uri, offset, cancellation, supportedMembers);
                bool direct = false, unsupported = false; int work = 0;
                foreach (var region in entry.Regions)
                {
                    cancellation.ThrowIfCancellationRequested();
                    foreach (int mapped in region.Composition.Offsets(uri, offset))
                    {
                        foreach (var binding in region.Composition.Semantics.Bindings)
                        {
                            cancellation.ThrowIfCancellationRequested();
                            if (++work > 100000) { throw new GuardedQueryBudgetException("Guarded query coverage budget exceeded."); }
                            if (binding.Span.Start <= mapped && mapped < binding.Span.End)
                            {
                                if (binding.Candidates.Count != 0 || binding.Reason == "Unresolved name" || binding.Reason == "Unresolved type" || supportedMembers.Contains((region.Composition, binding.Span.Start, binding.Span.Length))) { direct = true; }
                                else { unsupported = true; }
                            }
                        }
                    }
                }
                if (unsupported) { return new GuardedQueryResult(GuardedQueryStatus.UnsupportedContext, Array.Empty<GuardedLookupCandidate>(), "At least one mapped alternative requires unsupported contextual lookup."); }
                if (candidates.Count != 0) { return new GuardedQueryResult(GuardedQueryStatus.Resolved, candidates); }
                return new GuardedQueryResult(direct ? GuardedQueryStatus.NoBinding : GuardedQueryStatus.UnsupportedContext, candidates);
            }
            catch (GuardedQueryBudgetException error)
            { return new GuardedQueryResult(GuardedQueryStatus.BudgetExceeded, Array.Empty<GuardedLookupCandidate>(), error.Message); }
            catch (GuardedAnalysisException error) when (error.Status == GuardedAnalysisStatus.BudgetExceeded)
            { return new GuardedQueryResult(GuardedQueryStatus.BudgetExceeded, Array.Empty<GuardedLookupCandidate>(), error.Message); }
        }
        public static IReadOnlyList<GuardedLookupCandidate> Resolve(GuardedDeclarations entry, PresenceConditions conditions, string uri, int offset, CancellationToken cancellation = default)
        { return ResolveCore(entry, conditions, uri, offset, cancellation, null); }
        private static IReadOnlyList<GuardedLookupCandidate> ResolveCore(GuardedDeclarations entry, PresenceConditions conditions, string uri, int offset, CancellationToken cancellation, HashSet<(ComposedHlsl, int, int)>? supportedMembers)
        {
            var result = new List<GuardedLookupCandidate>();
            if (entry.Limitations.Count != 0) { return result.AsReadOnly(); }
            int work = 0;
            void Tick()
            { cancellation.ThrowIfCancellationRequested(); if (++work > 100000) { throw new GuardedQueryBudgetException("Guarded lookup work budget exceeded."); } }
            void Add(PresenceCondition active, HlslSymbol symbol, ComposedHlsl composition)
            {
                cancellation.ThrowIfCancellationRequested();
                if (result.Count >= 128) { throw new GuardedQueryBudgetException("Guarded lookup candidate budget exceeded."); }
                result.Add(new GuardedLookupCandidate(active, symbol, composition));
            }
            foreach (var useRegion in entry.Regions)
            {
                cancellation.ThrowIfCancellationRequested();
                foreach (int mapped in useRegion.Composition.Offsets(uri, offset))
                {
                    var binding = useRegion.Composition.Semantics.Bindings.FirstOrDefault(b => b.Span.Start <= mapped && mapped < b.Span.End);
                    if (binding == null)
                    {
                        foreach (var symbol in useRegion.Composition.Semantics.Symbols)
                        { Tick(); if (symbol.Declaration.Start <= mapped && mapped < symbol.Declaration.End) { Add(useRegion.Condition, symbol, useRegion.Composition); } }
                        continue;
                    }
                    if (binding.Candidates.Count != 0)
                    {
                        foreach (var symbol in binding.Candidates) { Add(useRegion.Condition, symbol, useRegion.Composition); }
                        if (binding.Candidates.Any(s => !ReferenceEquals(s.Scope, useRegion.Composition.Semantics.RootScope))) { continue; }
                    }
                    // Only the binder's direct unresolved name/type sites may consult the
                    // entry root. Unknown members must never turn into same-name globals.
                    if (binding.Reason == "Unknown owner or member")
                    { if (ResolveSimpleMember(entry, conditions, useRegion, binding, Tick, Add, cancellation)) { supportedMembers?.Add((useRegion.Composition, binding.Span.Start, binding.Span.Length)); } continue; }
                    bool type = binding.Reason == "Unresolved type";
                    if (!type && binding.Reason != "Unresolved name" && binding.Candidates.Count == 0) { continue; }
                    foreach (var declarationRegion in entry.Regions)
                    {
                        Tick();
                        if (declarationRegion.Ordinal >= useRegion.Ordinal) { continue; }
                        foreach (var symbol in declarationRegion.Composition.Semantics.RootScope.Symbols)
                        {
                            Tick();
                            if (symbol.Name != binding.Name || type && symbol.Kind != HlslSymbolKind.Structure) { continue; }
                            var active = conditions.And(useRegion.Condition, declarationRegion.Condition);
                            if (conditions.IsSatisfiable(active, cancellation, 32) == false) { continue; }
                            Add(active, symbol, declarationRegion.Composition);
                        }
                    }
                }
            }
            return result.AsReadOnly();
        }
    }
}
