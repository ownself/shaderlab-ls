using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace ShaderLab.Workspaces
{
    /// <summary>Single incremental inventory owner shared by synchronous and dispatch-driven callers.</summary>
    public sealed class WorkspaceInventoryTransaction : IDisposable
    {
        private readonly WorkspaceFileProvider provider;
        private readonly WorkspaceIndexScope scope;
        private readonly int maximumEntries;
        private readonly long maximumCharacters;
        private readonly IReadOnlyList<WorkspaceFile> overlays;
        private readonly List<WorkspaceFile> files = new();
        private readonly Dictionary<string, FileAttributes> entries = new(WorkspaceFileProvider.PathComparer);
        private readonly HashSet<string> directories = new(WorkspaceFileProvider.PathComparer);
        private IEnumerator<bool>? iterator;
        private CancellationToken token;
        private bool disposed;
        public WorkspaceInventoryTransaction(WorkspaceFileProvider provider, WorkspaceIndexScope scope, int maximumEntries = 4096, long maximumCharacters = 16 * 1024 * 1024)
        {
            this.provider = provider; this.scope = scope; this.maximumEntries = maximumEntries; this.maximumCharacters = maximumCharacters;
            overlays = provider.CaptureOverlays(maximumEntries);
        }
        public object Generation { get; } = new object();
        public bool Completed { get; private set; }
        public bool EnumerationComplete { get; private set; } = true;
        public IReadOnlyList<WorkspaceFile> Files => Completed ? files.AsReadOnly() : Array.Empty<WorkspaceFile>();
        public bool Step(CancellationToken cancellation = default)
        {
            if (disposed) { throw new ObjectDisposedException(nameof(WorkspaceInventoryTransaction)); }
            token = cancellation;
            try
            {
                cancellation.ThrowIfCancellationRequested();
                iterator ??= Enumerate().GetEnumerator(); return iterator.MoveNext();
            }
            catch { Dispose(); throw; }
        }
        private IEnumerable<bool> Enumerate()
        {
            var paths = new HashSet<string>(WorkspaceFileProvider.PathComparer);
            var pending = new Stack<string>(scope.Roots); int count = 0;
            while (pending.Count != 0)
            {
                token.ThrowIfCancellationRequested();
                string directory = pending.Pop();
                if (!scope.Contains(directory) || !directories.Add(directory)) { continue; }
                FileAttributes attributes = File.GetAttributes(directory);
                if ((attributes & FileAttributes.ReparsePoint) != 0) { EnumerationComplete = false; continue; }
                if ((attributes & FileAttributes.Directory) == 0) { throw new IOException("Workspace root is not a directory."); }
                entries[directory] = attributes;
                using var enumerator = Directory.EnumerateFileSystemEntries(directory).GetEnumerator(); int slice = 0;
                while (enumerator.MoveNext())
                {
                    token.ThrowIfCancellationRequested();
                    if (++count > maximumEntries) { throw new IOException("Workspace entry budget exceeded."); }
                    string path = WorkspaceFileProvider.Normalize(enumerator.Current);
                    if (scope.Contains(path))
                    {
                        attributes = File.GetAttributes(path); entries[path] = attributes;
                        if ((attributes & FileAttributes.ReparsePoint) != 0) { EnumerationComplete = false; }
                        else if ((attributes & FileAttributes.Directory) != 0) { pending.Push(path); }
                        else if (IsSource(path)) { paths.Add(path); }
                    }
                    if (++slice == 32) { slice = 0; yield return true; }
                }
                yield return true;
            }
            foreach (var overlay in overlays)
            {
                token.ThrowIfCancellationRequested();
                if (scope.Contains(overlay.Path) && IsSource(overlay.Path)) { paths.Add(overlay.Path); }
                if (paths.Count > maximumEntries) { throw new IOException("Workspace source count budget exceeded."); }
                yield return true;
            }
            long characters = 0;
            foreach (string path in paths.OrderBy(p => p, WorkspaceFileProvider.PathComparer))
            {
                token.ThrowIfCancellationRequested();
                // Source admission is separate from semantic limits; retain large files as explicit semantic gaps.
                WorkspaceFile file = provider.ReadInventory(path) ?? throw new IOException("Workspace source disappeared.");
                if ((characters += file.Snapshot.Length) > maximumCharacters) { throw new IOException("Workspace character budget exceeded."); }
                files.Add(file); yield return true;
            }
            foreach (bool step in VerifyMembership()) { yield return step; }
            foreach (var file in files)
            { if (!FileCurrent(file)) { throw new IOException("Workspace source changed."); } yield return true; }
            if (!OverlaysCurrent()) { throw new IOException("Workspace overlays changed."); }
            token.ThrowIfCancellationRequested(); Completed = true;
        }
        private IEnumerable<bool> VerifyMembership()
        {
            var verified = new HashSet<string>(WorkspaceFileProvider.PathComparer); int count = 0;
            foreach (string directory in directories)
            {
                token.ThrowIfCancellationRequested();
                if (!entries.TryGetValue(directory, out var expected)) { continue; }
                if (File.GetAttributes(directory) != expected) { throw new IOException("Workspace directory changed."); }
                verified.Add(directory);
                using var enumerator = Directory.EnumerateFileSystemEntries(directory).GetEnumerator(); int slice = 0;
                while (enumerator.MoveNext())
                {
                    token.ThrowIfCancellationRequested();
                    if (++count > maximumEntries) { throw new IOException("Workspace verification budget exceeded."); }
                    string path = WorkspaceFileProvider.Normalize(enumerator.Current);
                    if (scope.Contains(path))
                    {
                        if (!entries.TryGetValue(path, out expected) || File.GetAttributes(path) != expected) { throw new IOException("Workspace membership changed."); }
                        verified.Add(path);
                    }
                    if (++slice == 32) { slice = 0; yield return true; }
                }
                yield return true;
            }
            if (entries.Keys.Any(path => !verified.Contains(path))) { throw new IOException("Workspace membership changed."); }
        }
        public bool IsCurrent(CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested(); if (!Completed || disposed) { return false; }
            token = cancellation;
            try
            {
                foreach (bool _ in VerifyMembership()) { }
                foreach (var file in files) { token.ThrowIfCancellationRequested(); if (!FileCurrent(file)) { return false; } }
                return OverlaysCurrent();
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
        public bool SourcesCurrent(CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            foreach (var file in files) { cancellation.ThrowIfCancellationRequested(); if (!FileCurrent(file)) { return false; } }
            bool current = OverlaysCurrent(); cancellation.ThrowIfCancellationRequested(); return current;
        }
        private bool OverlaysCurrent()
        {
            var before = overlays.Where(f => scope.Contains(f.Path) && IsSource(f.Path)).ToArray();
            var now = provider.CaptureOverlays(maximumEntries).Where(f => scope.Contains(f.Path) && IsSource(f.Path)).ToArray();
            var snapshots = before.ToDictionary(f => f.Path, f => f.Snapshot, WorkspaceFileProvider.PathComparer);
            return now.Length == before.Length && now.All(f => snapshots.TryGetValue(f.Path, out var snapshot) && ReferenceEquals(snapshot, f.Snapshot));
        }
        private bool FileCurrent(WorkspaceFile file)
        {
            var now = provider.ReadInventory(file.Path);
            return now != null && now.IsOverlay == file.IsOverlay && now.Uri == file.Uri &&
                (file.IsOverlay ? ReferenceEquals(now.Snapshot, file.Snapshot) : now.Snapshot.Text == file.Snapshot.Text);
        }
        public static bool IsSource(string path) => new[] { ".shader", ".hlsl", ".hlsli", ".cginc", ".cg", ".compute" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
        public void Dispose() { if (disposed) { return; } disposed = true; iterator?.Dispose(); }
    }
}
