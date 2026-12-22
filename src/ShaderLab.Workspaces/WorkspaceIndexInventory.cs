using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace ShaderLab.Workspaces
{
    /// <summary>Immutable source candidates, not semantic consumers or confirmed references.</summary>
    public sealed class WorkspaceIndexInventory
    {
        internal WorkspaceIndexInventory(object generation, WorkspaceIndexScope scope, object configuration,
            List<WorkspaceFile> files, WorkspaceInventoryTransaction transaction, bool enumerationComplete)
        {
            Generation = generation; Scope = scope; Configuration = configuration;
            Files = files.AsReadOnly(); Transaction = transaction; EnumerationComplete = enumerationComplete;
        }
        public object Generation { get; }
        public WorkspaceIndexScope Scope { get; }
        public object Configuration { get; }
        public IReadOnlyList<WorkspaceFile> Files { get; }
        internal WorkspaceInventoryTransaction Transaction { get; }
        // Skipped reparse points are deliberately not followed beyond the agreed physical scope.
        public bool EnumerationComplete { get; }
        public IndexCoverageSnapshot CreateCoverage(IEnumerable<IndexContextCoverage> contexts)
        { return new IndexCoverageSnapshot(Generation, Scope, Configuration, false, contexts); }
    }

    /// <summary>
    /// Serialized owner. Explicit rebuild only; no timer, tasks, or interaction with mandatory analysis.
    /// File/configuration/scope notifications must invalidate before a new inventory is published.
    /// </summary>
    public sealed class WorkspaceIndexInventoryStore
    {
        private readonly WorkspaceFileProvider provider;
        private readonly int maximumEntries;
        private readonly long maximumCharacters;
        public WorkspaceIndexInventoryStore(WorkspaceFileProvider provider, WorkspaceIndexScope scope,
            object configuration, int maximumEntries = 4096, long maximumCharacters = 16 * 1024 * 1024)
        {
            this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
            Scope = scope ?? throw new ArgumentNullException(nameof(scope));
            Configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
            if (maximumEntries < 1 || maximumCharacters < 1) { throw new ArgumentOutOfRangeException(nameof(maximumEntries)); }
            this.maximumEntries = maximumEntries; this.maximumCharacters = maximumCharacters;
        }
        public WorkspaceIndexScope Scope { get; private set; }
        public object Configuration { get; private set; }
        public object Generation { get; private set; } = new object();
        public WorkspaceIndexInventory? Current { get; private set; }
        public void Invalidate() { Current?.Transaction.Dispose(); Generation = new object(); Current = null; }
        public void Configure(WorkspaceIndexScope scope, object configuration)
        {
            ArgumentNullException.ThrowIfNull(scope); ArgumentNullException.ThrowIfNull(configuration);
            if (ReferenceEquals(scope, Scope) && ReferenceEquals(configuration, Configuration)) { return; }
            Scope = scope; Configuration = configuration; Invalidate();
        }
        public bool IsCurrent(WorkspaceIndexInventory inventory, CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            bool current = ReferenceEquals(Current, inventory) && ReferenceEquals(Generation, inventory.Generation) &&
                ReferenceEquals(Scope, inventory.Scope) && ReferenceEquals(Configuration, inventory.Configuration) &&
                inventory.Transaction.IsCurrent(cancellation);
            cancellation.ThrowIfCancellationRequested();
            return current;
        }
        public WorkspaceIndexInventory Rebuild(CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            object previousGeneration = Generation;
            var scope = Scope; object configuration = Configuration;
            var transaction = new WorkspaceInventoryTransaction(provider, scope, maximumEntries, maximumCharacters);
            try { while (transaction.Step(cancellation)) { } }
            catch { transaction.Dispose(); throw; }
            cancellation.ThrowIfCancellationRequested();
            if (!ReferenceEquals(previousGeneration, Generation) || !ReferenceEquals(scope, Scope) || !ReferenceEquals(configuration, Configuration))
            { transaction.Dispose(); throw new InvalidOperationException("Workspace inventory inputs changed during construction."); }
            object generation = transaction.Generation;
            var inventory = new WorkspaceIndexInventory(generation, scope, configuration,
                new List<WorkspaceFile>(transaction.Files), transaction, transaction.EnumerationComplete);
            Current?.Transaction.Dispose();
            Generation = generation; Current = inventory;
            return inventory;
        }
        private static bool IsSource(string path)
        {
            string extension = Path.GetExtension(path);
            return extension.Equals(".shader", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".hlsl", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".hlsli", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".cginc", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".compute", StringComparison.OrdinalIgnoreCase);
        }
    }
}
