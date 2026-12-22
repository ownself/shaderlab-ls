using System;
using System.Collections.Generic;
using System.Threading;

namespace ShaderLab.Workspaces
{
    /// <summary>Dispatch-pump owned dependency registrations; configuration identity is immutable per generation.</summary>
    public sealed class EntryDependencyStore
    {
        private sealed class Registration
        {
            public Registration(DependencySnapshot snapshot, object configuration, HashSet<string> paths, long order, Action<string> pathAdded)
            { Snapshot = snapshot; Configuration = configuration; Paths = paths; Order = order; PathAdded = pathAdded; }
            public DependencySnapshot Snapshot { get; }
            public object Configuration { get; }
            public HashSet<string> Paths { get; }
            public long Order { get; }
            public Action<string> PathAdded { get; }
        }
        private readonly Dictionary<string, Registration> entries = new Dictionary<string, Registration>(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> entriesByPath = new Dictionary<string, HashSet<string>>(WorkspaceFileProvider.PathComparer);
        private long nextOrder;

        public void Register(string entry, DependencySnapshot snapshot, object configuration)
        {
            // Normalize the initial read set before mutation; later reads add edges via the observer.
            var paths = new HashSet<string>(WorkspaceFileProvider.PathComparer);
            foreach (string path in snapshot.Paths) { paths.Add(WorkspaceFileProvider.Normalize(path)); }
            entries.TryGetValue(entry, out Registration? previous);
            long order = previous?.Order ?? nextOrder;
            long followingOrder = previous == null ? checked(nextOrder + 1) : nextOrder;
            var registration = new Registration(snapshot, configuration, paths, order, path =>
            {
                if (paths.Add(path)) { AddEdge(entry, path); }
            });
            if (previous != null) { RemoveEdges(entry, previous); }
            entries[entry] = registration;
            foreach (string path in paths) { AddEdge(entry, path); }
            snapshot.PathAdded += registration.PathAdded;
            nextOrder = followingOrder;
        }
        private void AddEdge(string entry, string path)
        {
            if (!entriesByPath.TryGetValue(path, out HashSet<string>? affected))
            { affected = new HashSet<string>(StringComparer.Ordinal); entriesByPath.Add(path, affected); }
            affected.Add(entry);
        }
        private void RemoveEdges(string entry, Registration registration)
        {
            registration.Snapshot.PathAdded -= registration.PathAdded;
            foreach (string path in registration.Paths)
            {
                HashSet<string> affected = entriesByPath[path];
                affected.Remove(entry);
                if (affected.Count == 0) { entriesByPath.Remove(path); }
            }
        }
        public void Remove(string entry)
        {
            if (entries.TryGetValue(entry, out Registration? registration))
            { RemoveEdges(entry, registration); entries.Remove(entry); }
        }
        public void Clear()
        {
            foreach (Registration registration in entries.Values) { registration.Snapshot.PathAdded -= registration.PathAdded; }
            entries.Clear(); entriesByPath.Clear(); nextOrder = 0;
        }
        public IReadOnlyList<string> AffectedBy(string filePath)
        {
            string path = WorkspaceFileProvider.Normalize(filePath);
            var result = entriesByPath.TryGetValue(path, out HashSet<string>? affected) ? new List<string>(affected) : new List<string>();
            // Publication order follows registration order, including across replacement.
            result.Sort((left, right) => entries[left].Order.CompareTo(entries[right].Order));
            return result.AsReadOnly();
        }
        public bool IsCurrent(string entry, object configuration, CancellationToken cancellation = default)
        {
            return entries.TryGetValue(entry, out Registration? value) && ReferenceEquals(value.Configuration, configuration) && value.Snapshot.IsCurrent(cancellation);
        }
        /// <summary>One notification's candidate union; only candidates incur filesystem freshness reads.</summary>
        public IReadOnlyList<string> CaptureStaleAffectedBy(IEnumerable<string> filePaths, object configuration, CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            var paths = new HashSet<string>(WorkspaceFileProvider.PathComparer);
            foreach (string path in filePaths)
            {
                cancellation.ThrowIfCancellationRequested();
                paths.Add(WorkspaceFileProvider.Normalize(path));
            }
            var candidates = new HashSet<string>(StringComparer.Ordinal);
            foreach (string path in paths)
            {
                cancellation.ThrowIfCancellationRequested();
                if (entriesByPath.TryGetValue(path, out HashSet<string>? affected)) { candidates.UnionWith(affected); }
                // Directory notifications (including deleted parents) need descendant file edges.
                // This scans only indexed names, never the filesystem.
                foreach (var edge in entriesByPath)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (DependencySnapshot.IsSameOrAncestor(path, edge.Key)) { candidates.UnionWith(edge.Value); }
                }
            }
            foreach (var pair in entries)
            {
                cancellation.ThrowIfCancellationRequested();
                // Query live observations: captures can grow after registration.
                if (!candidates.Contains(pair.Key) && pair.Value.Snapshot.MayDirectoriesBeAffected(paths, cancellation)) { candidates.Add(pair.Key); }
            }
            var ordered = new List<string>(candidates);
            ordered.Sort((left, right) => entries[left].Order.CompareTo(entries[right].Order));
            var result = new List<string>();
            foreach (string entry in ordered)
            {
                cancellation.ThrowIfCancellationRequested();
                Registration registration = entries[entry];
                if (!ReferenceEquals(configuration, registration.Configuration) || !registration.Snapshot.IsCurrent(cancellation)) { result.Add(entry); }
            }
            return result.AsReadOnly();
        }
        public IReadOnlyList<string> CaptureStale(object configuration, CancellationToken cancellation = default)
        {
            List<string> result = new List<string>();
            foreach (var pair in entries)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!ReferenceEquals(configuration, pair.Value.Configuration) || !pair.Value.Snapshot.IsCurrent(cancellation)) { result.Add(pair.Key); }
            }
            return result.AsReadOnly();
        }
    }
}
