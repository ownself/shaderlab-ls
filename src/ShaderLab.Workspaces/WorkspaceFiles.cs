using System;
using System.IO;
using System.Text;
using ShaderLab.Text;

namespace ShaderLab.Workspaces
{
    public sealed class WorkspaceFile
    {
        internal WorkspaceFile(string path, string uri, TextSnapshot snapshot, bool overlay)
        { Path = path; Uri = uri; Snapshot = snapshot; IsOverlay = overlay; }
        public string Path { get; }
        public string Uri { get; }
        public TextSnapshot Snapshot { get; }
        public bool IsOverlay { get; }
        public SourceDocument AsSourceDocument(string languageId) { return new SourceDocument(Uri, languageId, Snapshot); }
    }

    /// <summary>Reads only requested files. No directory index, persisted cache or background IO.</summary>
    public sealed class WorkspaceFileProvider
    {
        private const int MaxDiskCacheEntries = 512;
        private static readonly long MinCacheAgeTicks = 2 * TimeSpan.TicksPerSecond;
        private static readonly object DiskCacheLock = new object();
        private static readonly System.Collections.Generic.Dictionary<string, (long LastWriteTicks, long FileLength, TextSnapshot Snapshot)> DiskCache =
            new System.Collections.Generic.Dictionary<string, (long, long, TextSnapshot)>(PathComparer);

        private readonly DocumentStore documents;
        private readonly int maximumLength;
        private readonly Func<string, Stream> openRead;
        private readonly bool useDiskCache;
        public WorkspaceFileProvider(DocumentStore documents, int maximumLength = 4 * 1024 * 1024)
            : this(documents, maximumLength, path => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), useDiskCache: true) { }
        internal WorkspaceFileProvider(DocumentStore documents, int maximumLength, Func<string, Stream> openRead)
            : this(documents, maximumLength, openRead, useDiskCache: false) { }
        private WorkspaceFileProvider(DocumentStore documents, int maximumLength, Func<string, Stream> openRead, bool useDiskCache)
        {
            ArgumentNullException.ThrowIfNull(documents);
            if (maximumLength < 1) { throw new ArgumentOutOfRangeException(nameof(maximumLength)); }
            this.documents = documents; this.maximumLength = maximumLength;
            this.openRead = openRead ?? throw new ArgumentNullException(nameof(openRead));
            this.useDiskCache = useDiskCache;
        }
        public static StringComparer PathComparer { get { return OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal; } }
        public static string Normalize(string path) { return System.IO.Path.GetFullPath(path); }
        public System.Collections.Generic.IReadOnlyList<WorkspaceFile> CaptureOverlays(int maximumFiles = 4096)
        {
            if (maximumFiles < 1) { throw new ArgumentOutOfRangeException(nameof(maximumFiles)); }
            if (documents.Count > maximumFiles) { throw new WorkspaceResourceLimitException("Workspace overlay count budget exceeded."); }
            var result = new System.Collections.Generic.List<WorkspaceFile>();
            foreach (OpenDocument document in documents.CaptureAll())
            {
                if (System.Uri.TryCreate(document.Uri, UriKind.Absolute, out Uri? uri) && uri.IsFile)
                {
                    if (result.Count >= maximumFiles) { throw new WorkspaceResourceLimitException("Workspace overlay count budget exceeded."); }
                    result.Add(new WorkspaceFile(Normalize(uri.LocalPath), document.Uri, document.Snapshot, true));
                }
            }
            result.Sort((a, b) => PathComparer.Compare(a.Path, b.Path));
            return result.AsReadOnly();
        }
        internal WorkspaceFile? ReadInventory(string path) => new WorkspaceFileProvider(documents).Read(path);
        public WorkspaceFile? Read(string path)
        {
            string normalized = Normalize(path);
            foreach (OpenDocument document in documents.CaptureAll())
            {
                if (System.Uri.TryCreate(document.Uri, UriKind.Absolute, out Uri? uri) && uri.IsFile && PathComparer.Equals(Normalize(uri.LocalPath), normalized))
                {
                    CheckLength(document.Snapshot.Length);
                    return new WorkspaceFile(normalized, document.Uri, document.Snapshot, true);
                }
            }
            // Stat-validated cache for unmodified read-only workspace/package headers older than 2s.
            // Freshly written files (< 2s) always bypass cache to avoid same-tick timestamp collisions.
            long diskTicks = 0;
            long diskLength = 0;
            bool cacheEligible = false;
            if (useDiskCache)
            {
                try
                {
                    var info = new FileInfo(normalized);
                    if (info.Exists)
                    {
                        diskTicks = info.LastWriteTimeUtc.Ticks;
                        diskLength = info.Length;
                        cacheEligible = diskTicks != 0 && (DateTime.UtcNow.Ticks - diskTicks) > MinCacheAgeTicks;
                        if (cacheEligible)
                        {
                            lock (DiskCacheLock)
                            {
                                if (DiskCache.TryGetValue(normalized, out var cached) &&
                                    cached.LastWriteTicks == diskTicks && cached.FileLength == diskLength)
                                {
                                    CheckLength(cached.Snapshot.Length);
                                    return new WorkspaceFile(normalized, new Uri(normalized).AbsoluteUri, cached.Snapshot, false);
                                }
                            }
                        }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            // Existence probes collapse access/I/O failures into absence. Only an actual
            // not-found open is a missing dependency; other failures remain terminal.
            Stream stream;
            try { stream = openRead(normalized); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            // Bound memory even when a dependency is accidentally a binary or huge generated file.
            using StreamReader reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
            char[] buffer = new char[4096];
            StringBuilder text = new StringBuilder();
            int read;
            while ((read = reader.Read(buffer, 0, Math.Min(buffer.Length, maximumLength - text.Length + 1))) > 0)
            {
                CheckLength(text.Length + read);
                text.Append(buffer, 0, read);
            }
            var snapshot = new TextSnapshot(text.ToString(), 0);
            if (cacheEligible)
            {
                lock (DiskCacheLock)
                {
                    if (DiskCache.Count >= MaxDiskCacheEntries) { DiskCache.Clear(); }
                    DiskCache[normalized] = (diskTicks, diskLength, snapshot);
                }
            }
            return new WorkspaceFile(normalized, new Uri(normalized).AbsoluteUri, snapshot, false);
        }
        private void CheckLength(int length)
        { if (length > maximumLength) { throw new WorkspaceResourceLimitException("Dependency exceeds the UTF-16 file budget."); } }
    }
}
