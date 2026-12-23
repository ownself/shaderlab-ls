using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.Preprocessing;
using ShaderLab.Semantics;
using ShaderLab.Syntax.Hlsl;

namespace ShaderLab.LanguageServer.Analysis
{
    // Owned by one Program. Candidate names are discovery keys only; edges require
    // owned syntax, earlier visibility, complete coverage and disjoint identities.
    internal sealed class GuardedDeclaredTypes
    {
        internal sealed record Edge(GuardedDeclaration Target, PresenceCondition Condition);
        internal sealed record Slot(ComposedHlsl Composition, HlslSymbol Owner, HlslNode Syntax,
            int Ordinal, string IncludeInstance, HlslType Type, IReadOnlyList<Edge> Edges);
        private readonly Dictionary<string, IReadOnlyList<(GuardedDeclaration Declaration, int Ordinal)>> candidates;
        private readonly PresenceConditions conditions;
        internal GuardedAggregateMember? RejectedMember { get; private set; }
        internal IReadOnlyList<Slot> Fields { get; private set; } = Array.Empty<Slot>();
        private int work;
        private readonly int maximumWork;
        private readonly CancellationToken cancellation;
        private void Tick()
        {
            cancellation.ThrowIfCancellationRequested();
            if (++work > maximumWork) { throw new GuardedQueryBudgetException("Guarded declared-type work budget exceeded (consumed=" + work + ", limit=" + maximumWork + ")."); }
        }
        internal GuardedDeclaredTypes(IReadOnlyList<GuardedDeclaration> declarations, IReadOnlyList<GuardedRegionAnalysis> regions,
            PresenceConditions conditions, CancellationToken cancellation, int maximumWork = 100000)
        {
            this.conditions = conditions; this.cancellation = cancellation; this.maximumWork = maximumWork;
            var ordinals = new Dictionary<ComposedHlsl, int>();
            foreach (var region in regions) { Tick(); ordinals.Add(region.Composition, region.Ordinal); }
            var buckets = new Dictionary<string, List<(GuardedDeclaration, int)>>(StringComparer.Ordinal);
            foreach (var declaration in declarations)
            {
                Tick(); if (declaration.Container < 0 || declaration.Symbol.Kind != HlslSymbolKind.Structure) { continue; }
                if (!buckets.TryGetValue(declaration.Symbol.Name, out var bucket))
                { bucket = new(); buckets.Add(declaration.Symbol.Name, bucket); }
                bucket.Add((declaration, ordinals[declaration.Composition]));
            }
            candidates = new(StringComparer.Ordinal);
            foreach (var pair in buckets) { Tick(); candidates.Add(pair.Key, pair.Value.AsReadOnly()); }
        }
        internal static bool Named(HlslType type)
        {
            int depth = 0;
            while (type.ElementType != null && depth++ < 64) { type = type.ElementType; }
            return depth >= 64 || type.Kind == HlslTypeKind.Unknown || type.Kind == HlslTypeKind.Structure;
        }
        internal bool Validate(IReadOnlyList<GuardedAggregateMember> members, CancellationToken cancellation)
        {
            var slots = new List<Slot>(); int edgeCount = 0;
            foreach (var member in members)
            {
                // Struct member methods do not introduce by-value field storage cycles.
                Tick(); if (member.Symbol.Kind == HlslSymbolKind.Function || !Named(member.Symbol.Type)) { continue; }
                var slot = Resolve(member.Composition, member.Symbol, member.Ordinal, member.IncludeInstance, member.Condition, Tick, cancellation);
                if (slot == null || slot.Edges.Any(e => e.Target.Container == member.Container)) { RejectedMember = member; return false; }
                edgeCount += slot.Edges.Count;
                if (edgeCount > 4096) { throw new GuardedQueryBudgetException("Guarded declared-type edge budget exceeded (limit=4096)."); }
                slots.Add(slot);
            }
            // Strictly decreasing declaration ordinals make by-value cycles impossible.
            // The explicit same-container check excludes self types despite their earlier header.
            Fields = slots.AsReadOnly(); return true;
        }
        internal Slot? Resolve(ComposedHlsl composition, HlslSymbol symbol, int ordinal, string instance,
            PresenceCondition domain, Action tick, CancellationToken cancellation)
        {
            HlslType type = symbol.Kind == HlslSymbolKind.Function ? symbol.FunctionSignature!.ReturnType : symbol.Type;
            int depth = 0;
            while (type.Kind == HlslTypeKind.Array && type.ElementType != null)
            { tick(); if (++depth > 64 || type.ArrayDimension == null || type.ArrayDimension.ExtentKind != HlslArrayExtentKind.KnownConstant) { return null; } type = type.ElementType; }
            if (type.Kind != HlslTypeKind.Unknown && type.Kind != HlslTypeKind.Structure) { return null; }
            var owned = new OwnedDeclaredTypeSyntax(Array.Empty<GuardedRegionAnalysis>(), tick);
            var ownedSlot = owned.OwnedSymbolSlot(composition, symbol);
            var syntax = ownedSlot?.Type;
            var token = syntax == null ? null : owned.PlainTypeName(syntax);
            if (syntax == null || token == null || token.Text != type.Name) { return null; }
            var edges = new List<Edge>(); var covered = conditions.False;
            foreach (var candidate in candidates.GetValueOrDefault(token.Text) ?? Array.Empty<(GuardedDeclaration Declaration, int Ordinal)>())
            {
                tick(); var target = candidate.Declaration;
                if (candidate.Ordinal >= ordinal) { continue; }
                var active = conditions.And(domain, target.Condition);
                var satisfiable = conditions.IsSatisfiable(active, cancellation, 32);
                if (satisfiable == null) { return null; }
                if (satisfiable == false) { continue; }
                foreach (var edge in edges)
                { tick(); if (conditions.IsSatisfiable(conditions.And(edge.Condition, active), cancellation, 32) != false) { return null; } }
                if (edges.Count >= 64) { throw new GuardedQueryBudgetException("Guarded declared-type candidate budget exceeded (limit=64)."); }
                edges.Add(new Edge(target, active)); covered = conditions.Or(covered, active);
            }
            if (conditions.IsSatisfiable(conditions.And(domain, conditions.Not(covered)), cancellation, 32) != false) { return null; }
            return new Slot(composition, symbol, syntax, ordinal, instance, symbol.Type, edges.AsReadOnly());
        }
    }
}
