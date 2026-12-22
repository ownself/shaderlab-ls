using System;
using System.Collections.Generic;
using System.Threading;

namespace ShaderLab.Workspaces
{
    /// <summary>
    /// Opaque identities supplied by the owning analysis. A physical file path is not
    /// an entry, Program, include composition, or semantic environment identity.
    /// Keep these owners alive for the lifetime of the coverage snapshot.
    /// </summary>
    public sealed class IndexContextIdentity : IEquatable<IndexContextIdentity>
    {
        public IndexContextIdentity(object entry, object program, object composition, object environment)
        {
            Entry = entry ?? throw new ArgumentNullException(nameof(entry));
            Program = program ?? throw new ArgumentNullException(nameof(program));
            Composition = composition ?? throw new ArgumentNullException(nameof(composition));
            Environment = environment ?? throw new ArgumentNullException(nameof(environment));
        }
        public object Entry { get; }
        public object Program { get; }
        public object Composition { get; }
        public object Environment { get; }
        public bool Equals(IndexContextIdentity? other)
        {
            return other != null && ReferenceEquals(Entry, other.Entry) &&
                ReferenceEquals(Program, other.Program) && ReferenceEquals(Composition, other.Composition) &&
                ReferenceEquals(Environment, other.Environment);
        }
        public override bool Equals(object? obj) { return Equals(obj as IndexContextIdentity); }
        public override int GetHashCode()
        {
            return HashCode.Combine(
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Entry),
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Program),
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Composition),
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Environment));
        }
    }

    [Flags]
    public enum IndexCoverageGap
    {
        None = 0,
        DiscoveryIncomplete = 1,
        ContextUnprocessed = 2,
        Unsupported = 4,
        BudgetExceeded = 8,
        UnknownDependency = 16,
        StaleDependency = 32,
        StaleGeneration = 64,
        ChangedScope = 128,
        ChangedConfiguration = 256,
        NoContexts = 512
    }

    /// <summary>A recorded outcome, not a claim derived from candidate location counts.</summary>
    public sealed class IndexContextCoverage
    {
        public IndexContextCoverage(IndexContextIdentity identity, IndexCoverageGap gaps,
            Func<CancellationToken, bool> isCurrent)
        {
            Identity = identity ?? throw new ArgumentNullException(nameof(identity));
            const IndexCoverageGap allowed = IndexCoverageGap.ContextUnprocessed | IndexCoverageGap.Unsupported |
                IndexCoverageGap.BudgetExceeded | IndexCoverageGap.UnknownDependency;
            if ((gaps & ~allowed) != 0) { throw new ArgumentOutOfRangeException(nameof(gaps)); }
            Gaps = gaps;
            this.isCurrent = isCurrent ?? throw new ArgumentNullException(nameof(isCurrent));
        }
        private readonly Func<CancellationToken, bool> isCurrent;
        public IndexContextIdentity Identity { get; }
        public IndexCoverageGap Gaps { get; }
        internal bool IsCurrent(CancellationToken cancellation) { return isCurrent(cancellation); }
    }

    /// <summary>
    /// Immutable inventory for one explicitly bounded scope. Scope and configuration
    /// tokens must change when roots/exclusions or semantic configuration change.
    /// DiscoveryComplete may only be supplied after enumerating the agreed scope and
    /// its actual consumers. Loaded documents alone never justify that assertion.
    /// </summary>
    public sealed class IndexCoverageSnapshot
    {
        private readonly IndexContextCoverage[] contexts;
        public IndexCoverageSnapshot(object generation, object scope, object configuration,
            bool discoveryComplete, IEnumerable<IndexContextCoverage> contexts)
        {
            Generation = generation ?? throw new ArgumentNullException(nameof(generation));
            Scope = scope ?? throw new ArgumentNullException(nameof(scope));
            Configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
            if (contexts == null) { throw new ArgumentNullException(nameof(contexts)); }
            var copy = new List<IndexContextCoverage>();
            var identities = new HashSet<IndexContextIdentity>();
            foreach (IndexContextCoverage context in contexts)
            {
                if (context == null) { throw new ArgumentException("Null context.", nameof(contexts)); }
                if (!identities.Add(context.Identity))
                { throw new ArgumentException("Duplicate analysis context identity.", nameof(contexts)); }
                copy.Add(context);
            }
            this.contexts = copy.ToArray();
            DiscoveryComplete = discoveryComplete;
        }
        public object Generation { get; }
        public object Scope { get; }
        public object Configuration { get; }
        public bool DiscoveryComplete { get; }
        public int ContextCount { get { return contexts.Length; } }

        /// <summary>
        /// Conservative whole-scope assessment: even an unrelated-looking gap vetoes
        /// closure until a later semantic relevance proof can exclude it. No results
        /// or edits are published here. Dependency callbacks must propagate failures;
        /// a failed check must never be converted to a complete result.
        /// </summary>
        public IndexCoverageGap Assess(object generation, object scope, object configuration,
            CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            IndexCoverageGap gaps = IndexCoverageGap.None;
            if (!ReferenceEquals(Generation, generation)) { gaps |= IndexCoverageGap.StaleGeneration; }
            if (!ReferenceEquals(Scope, scope)) { gaps |= IndexCoverageGap.ChangedScope; }
            if (!ReferenceEquals(Configuration, configuration)) { gaps |= IndexCoverageGap.ChangedConfiguration; }
            if (!DiscoveryComplete) { gaps |= IndexCoverageGap.DiscoveryIncomplete; }
            if (contexts.Length == 0) { gaps |= IndexCoverageGap.NoContexts; }
            foreach (IndexContextCoverage context in contexts)
            {
                cancellation.ThrowIfCancellationRequested();
                gaps |= context.Gaps;
                if (!context.IsCurrent(cancellation)) { gaps |= IndexCoverageGap.StaleDependency; }
            }
            cancellation.ThrowIfCancellationRequested();
            return gaps;
        }
    }
}
