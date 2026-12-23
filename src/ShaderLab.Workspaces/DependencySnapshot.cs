using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Linq;

namespace ShaderLab.Workspaces
{
    /// <summary>Per-entry capture. Callers retain configuration identity alongside this read set.</summary>
    public sealed class DependencySnapshot
    {
        private readonly object gate = new object();
        private readonly WorkspaceFileProvider provider;
        private readonly Dictionary<string, WorkspaceFile?> reads = new Dictionary<string, WorkspaceFile?>(WorkspaceFileProvider.PathComparer);
        private readonly int maximumFiles;
        private readonly long maximumCharacters;
        private long characters;
        private readonly bool captureReadFailures;
        private readonly Dictionary<string, string> failedReads = new Dictionary<string, string>(WorkspaceFileProvider.PathComparer);
        private readonly Dictionary<(string Path, string Pattern), IReadOnlyList<string>> directories = new Dictionary<(string, string), IReadOnlyList<string>>();
        private readonly Dictionary<string, (ShaderLab.Text.TextSnapshot Snapshot, object Parsed)> parsedPackageMetadata =
            new Dictionary<string, (ShaderLab.Text.TextSnapshot, object)>(WorkspaceFileProvider.PathComparer);
        internal int PackageMetadataJsonParseCount { get; private set; }
        internal T GetOrParsePackageMetadata<T>(string path, WorkspaceFile file, Func<string, T> parse) where T : class
        {
            string normalized = WorkspaceFileProvider.Normalize(path);
            lock (gate)
            {
                if (parsedPackageMetadata.TryGetValue(normalized, out var cached) &&
                    ReferenceEquals(cached.Snapshot, file.Snapshot) && cached.Parsed is T typed)
                { return typed; }
            }
            T parsed = parse(file.Snapshot.Text);
            lock (gate)
            {
                if (parsedPackageMetadata.TryGetValue(normalized, out var existing) &&
                    ReferenceEquals(existing.Snapshot, file.Snapshot) && existing.Parsed is T existingTyped)
                { return existingTyped; }
                PackageMetadataJsonParseCount++;
                parsedPackageMetadata[normalized] = (file.Snapshot, parsed);
                return parsed;
            }
        }
        public IReadOnlyList<string> Paths { get { lock (gate) { return reads.Keys.ToList().AsReadOnly(); } } }
        private Action<string>? pathAdded;
        // Observers run under gate after a successful read-set addition (including a missing file).
        // They must not acquire other locks or call back into snapshots. Registered reads and
        // subscription lifetimes remain dispatch-pump owned; this does not synchronize stores.
        internal event Action<string> PathAdded
        {
            add { lock (gate) { pathAdded += value; } }
            remove { lock (gate) { pathAdded -= value; } }
        }
        internal static IReadOnlyList<string> ListDirectories(string path, string pattern, CancellationToken token)
        {
            List<string> result = new List<string>();
            try
            {
                foreach (string item in Directory.EnumerateDirectories(path, pattern))
                {
                    token.ThrowIfCancellationRequested();
                    if (result.Count >= 256) { throw new WorkspaceResourceLimitException("Package directory enumeration budget exceeded."); }
                    result.Add(item);
                }
            }
            // Unix reports ENOTDIR (the path is a regular file) as DirectoryNotFoundException,
            // while Windows throws a plain IOException. Only real absence is an empty result.
            catch (DirectoryNotFoundException) when (!File.Exists(path)) { }
            result.Sort(WorkspaceFileProvider.PathComparer);
            return result.AsReadOnly();
        }
        public IReadOnlyList<string> CaptureDirectories(string path, string pattern, CancellationToken token = default)
        {
            lock (gate)
            {
            token.ThrowIfCancellationRequested();
            var key = (WorkspaceFileProvider.Normalize(path), pattern);
            if (directories.TryGetValue(key, out var old)) { return old; }
            if (directories.Count >= maximumFiles) { throw new WorkspaceResourceLimitException("Dependency directory count budget exceeded."); }
            var result = ListDirectories(key.Item1, pattern, token);
            directories.Add(key, result); return result;

            }
        }
        private readonly Dictionary<string, IReadOnlyList<string>> fileSystemEntries = new Dictionary<string, IReadOnlyList<string>>(WorkspaceFileProvider.PathComparer);
        private IReadOnlyList<string> ListFileSystemEntries(string path, CancellationToken token)
        {
            var result = new List<string>();
            foreach (string entry in Directory.EnumerateFileSystemEntries(path))
            {
                token.ThrowIfCancellationRequested();
                if (result.Count >= maximumFiles) { throw new WorkspaceResourceLimitException("Workspace directory entry budget exceeded."); }
                result.Add(entry);
            }
            result.Sort(WorkspaceFileProvider.PathComparer);
            token.ThrowIfCancellationRequested();
            return result.AsReadOnly();
        }
        public IReadOnlyList<string> CaptureFileSystemEntries(string path, CancellationToken token = default)
        {
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                string normalized = WorkspaceFileProvider.Normalize(path);
                if (fileSystemEntries.TryGetValue(normalized, out var old)) { return old; }
                if (fileSystemEntries.Count >= maximumFiles) { throw new WorkspaceResourceLimitException("Workspace directory count budget exceeded."); }
                var result = ListFileSystemEntries(normalized, token);
                fileSystemEntries.Add(normalized, result);
                return result;
            }
        }
        public DependencySnapshot(WorkspaceFileProvider provider, int maximumFiles = 256, long maximumCharacters = 16 * 1024 * 1024, bool captureReadFailures = false)
        {
            this.provider = provider ?? throw new ArgumentNullException(nameof(provider));
            if (maximumFiles < 1 || maximumCharacters < 1) { throw new ArgumentOutOfRangeException(nameof(maximumFiles)); }
            this.maximumFiles = maximumFiles; this.maximumCharacters = maximumCharacters; this.captureReadFailures = captureReadFailures;
        }
        public WorkspaceFile? Read(string path, CancellationToken token = default)
        {
            lock (gate)
            {
            token.ThrowIfCancellationRequested();
            string normalized = WorkspaceFileProvider.Normalize(path);
            if (reads.TryGetValue(normalized, out WorkspaceFile? old)) { return old; }
            if (failedReads.TryGetValue(normalized, out string? failure)) { throw new IOException(failure); }
            if (reads.Count + failedReads.Count >= maximumFiles) { throw new WorkspaceResourceLimitException("Dependency file count budget exceeded."); }
            WorkspaceFile? file;
            try { file = provider.Read(normalized); }
            catch (Exception error) when (captureReadFailures && (error is IOException || error is UnauthorizedAccessException))
            {
                // Failed attempts are charged and retained as failures, never successful empty reads.
                failedReads.Add(normalized, error.GetType().FullName + ": " + error.Message);
                throw;
            }
            token.ThrowIfCancellationRequested();
            long length = file?.Snapshot.Length ?? 0;
            if (characters + length > maximumCharacters) { throw new WorkspaceResourceLimitException("Dependency total UTF-16 budget exceeded."); }
            reads.Add(normalized, file); characters += length;
            pathAdded?.Invoke(normalized);
            return file;

            }
        }
        // Retention accounting includes missing reads and directory observations, not just files.
        public (IReadOnlyList<ShaderLab.Text.TextSnapshot> Sources, long MetadataUnits) RetainedInputs(CancellationToken token = default)
        {
            lock (gate)
            {
                var sources = new List<ShaderLab.Text.TextSnapshot>();
                long units = 0;
                foreach (var pair in reads) { token.ThrowIfCancellationRequested(); units += 1 + pair.Key.Length; if (pair.Value != null) { sources.Add(pair.Value.Snapshot); } }
                foreach (var pair in failedReads) { token.ThrowIfCancellationRequested(); units += 1 + pair.Key.Length + pair.Value.Length; }
                foreach (var pair in directories)
                {
                    token.ThrowIfCancellationRequested(); units += 1 + pair.Key.Path.Length + pair.Key.Pattern.Length;
                    foreach (var path in pair.Value) { token.ThrowIfCancellationRequested(); units += 1 + path.Length; }
                }
                foreach (var pair in fileSystemEntries)
                {
                    token.ThrowIfCancellationRequested(); units += 1 + pair.Key.Length;
                    foreach (var path in pair.Value) { token.ThrowIfCancellationRequested(); units += 1 + path.Length; }
                }
                return (sources.AsReadOnly(), units);
            }
        }
        public WorkspaceFile? Captured(string path)
        {
            lock (gate)
            {
            reads.TryGetValue(WorkspaceFileProvider.Normalize(path), out WorkspaceFile? file);
            return file;

            }
        }
        // Inputs are normalized. Descendants conservatively cover package creation via file
        // events; ancestors cover removal/rename of an observed directory or file's parent.
        internal static bool IsSameOrAncestor(string ancestor, string path)
        {
            if (WorkspaceFileProvider.PathComparer.Equals(ancestor, path)) { return true; }
            string prefix = Path.EndsInDirectorySeparator(ancestor) ? ancestor : ancestor + Path.DirectorySeparatorChar;
            return path.Length >= prefix.Length && WorkspaceFileProvider.PathComparer.Equals(prefix, path.Substring(0, prefix.Length));
        }
        internal bool MayDirectoriesBeAffected(IReadOnlyCollection<string> paths, CancellationToken token)
        {
            lock (gate)
            {
                foreach (var directory in directories.Keys)
                {
                    foreach (string path in paths)
                    {
                        token.ThrowIfCancellationRequested();
                        if (IsSameOrAncestor(directory.Path, path) || IsSameOrAncestor(path, directory.Path)) { return true; }
                    }
                }
                return false;
            }
        }
        public bool IsCurrent(CancellationToken token = default)
        {
            lock (gate)
            {
            token.ThrowIfCancellationRequested();
            foreach (var pair in fileSystemEntries)
            {
                token.ThrowIfCancellationRequested();
                try
                { if (!pair.Value.SequenceEqual(ListFileSystemEntries(pair.Key, token), WorkspaceFileProvider.PathComparer)) { return false; } }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }
            foreach (var pair in directories)
            {
                token.ThrowIfCancellationRequested();
                try
                { if (!pair.Value.SequenceEqual(ListDirectories(pair.Key.Path, pair.Key.Pattern, token), WorkspaceFileProvider.PathComparer)) { return false; } }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }
            foreach (var pair in failedReads)
            {
                token.ThrowIfCancellationRequested();
                try { provider.Read(pair.Key); return false; }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                { if (pair.Value != error.GetType().FullName + ": " + error.Message) { return false; } }
            }
            foreach (KeyValuePair<string, WorkspaceFile?> pair in reads)
            {
                token.ThrowIfCancellationRequested();
                WorkspaceFile? now;
                try { now = provider.Read(pair.Key); }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
                WorkspaceFile? before = pair.Value;
                if (before == null || now == null)
                { if (before != now) { return false; } continue; }
                if (before.IsOverlay != now.IsOverlay || before.Uri != now.Uri) { return false; }
                if (before.IsOverlay)
                { if (!ReferenceEquals(before.Snapshot, now.Snapshot)) { return false; } }
                else if (!string.Equals(before.Snapshot.Text, now.Snapshot.Text, StringComparison.Ordinal)) { return false; }
            }
            token.ThrowIfCancellationRequested();
            return true;

            }
        }
    }
}
