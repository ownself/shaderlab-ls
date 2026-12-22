using System;
using System.IO;
using System.Threading;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class WatchedDependencyInvalidationTests
    {
        private static DependencySnapshot Capture(params string[] paths)
        {
            var snapshot = new DependencySnapshot(new WorkspaceFileProvider(new DocumentStore()));
            foreach (string path in paths) { snapshot.Read(path); }
            return snapshot;
        }

        [Fact]
        public void NotificationUnionDeduplicatesNormalizesAndExcludesUnrelatedStaleEntries()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-watch-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string shared = Path.Combine(root, "shared.hlsl"), first = Path.Combine(root, "first.hlsl"), other = Path.Combine(root, "other.hlsl");
                File.WriteAllText(shared, "float before;");
                var store = new EntryDependencyStore(); var configuration = new object();
                var snapshot = Capture(shared);
                store.Register("z-first", snapshot, configuration);
                store.Register("a-second", Capture(shared), configuration);
                store.Register("unrelated", Capture(other), configuration);
                // Growth is live, including failed reads.
                snapshot.Read(first);
                File.WriteAllText(shared, "int after;"); File.WriteAllText(first, "float created;"); File.WriteAllText(other, "float silentlyChanged;");
                Assert.Equal(new[] { "z-first", "a-second" }, store.CaptureStaleAffectedBy(new[] { first, shared, Path.Combine(root, ".", "shared.hlsl"), shared }, configuration));
                Assert.Empty(store.CaptureStaleAffectedBy(new[] { root + "-sibling" }, configuration));
                Assert.Equal(3, store.CaptureStale(configuration).Count);
                store.Register("z-first", Capture(first), configuration);
                Assert.Equal(new[] { "a-second" }, store.CaptureStaleAffectedBy(new[] { shared }, configuration));
                store.Remove("a-second");
                Assert.Empty(store.CaptureStaleAffectedBy(new[] { shared }, configuration));
                Assert.Throws<OperationCanceledException>(() => store.CaptureStaleAffectedBy(new[] { shared }, configuration, new CancellationToken(true)));
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void MissingFileCreationDeletionAndAncestorEventsUseActualFreshness()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-watch-missing-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string path = Path.Combine(root, "missing.hlsl");
                var store = new EntryDependencyStore(); var configuration = new object();
                store.Register("entry", Capture(path), configuration);
                Assert.Empty(store.CaptureStaleAffectedBy(new[] { path }, configuration));
                File.WriteAllText(path, "float value;");
                Assert.Equal(new[] { "entry" }, store.CaptureStaleAffectedBy(new[] { path }, configuration));
                store.Register("entry", Capture(path), configuration);
                Assert.Empty(store.CaptureStaleAffectedBy(new[] { path }, configuration));
                File.Delete(path);
                Assert.Equal(new[] { "entry" }, store.CaptureStaleAffectedBy(new[] { root }, configuration));
                store.Clear();
                Assert.Empty(store.CaptureStaleAffectedBy(new[] { root }, configuration));
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void LiveDirectoryObservationsCoverPackageMembershipAndRespectPathBoundaries()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-watch-packages-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string cache = Path.Combine(root, "PackageCache");
                var store = new EntryDependencyStore(); var configuration = new object();
                var snapshot = Capture();
                store.Register("package", snapshot, configuration);
                // Added after registration; even an initially absent parent is observed.
                snapshot.CaptureDirectories(cache, "com.example@*");
                string package = Path.Combine(cache, "com.example@2");
                Directory.CreateDirectory(package);
                string header = Path.Combine(package, "Library", "new.hlsl");
                Assert.Empty(store.CaptureStaleAffectedBy(new[] { Path.Combine(root, "PackageCacheSibling", "new.hlsl") }, configuration));
                Assert.Equal(new[] { "package" }, store.CaptureStaleAffectedBy(new[] { header }, configuration));
                var replacement = Capture(); replacement.CaptureDirectories(cache, "com.example@*");
                store.Register("package", replacement, configuration);
                Assert.Empty(store.CaptureStaleAffectedBy(new[] { header }, configuration));
                Directory.CreateDirectory(Path.Combine(cache, "unmatched"));
                Assert.Empty(store.CaptureStaleAffectedBy(new[] { cache }, configuration));
                Directory.Delete(package);
                Assert.Equal(new[] { "package" }, store.CaptureStaleAffectedBy(new[] { cache }, configuration));
                store.Register("package", Capture(), configuration);
                Assert.Empty(store.CaptureStaleAffectedBy(new[] { cache }, configuration));
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
