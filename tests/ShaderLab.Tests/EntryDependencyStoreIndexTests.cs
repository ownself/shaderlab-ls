using System;
using System.IO;
using System.Threading;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class EntryDependencyStoreIndexTests
    {
        private static DependencySnapshot Capture(params string[] paths)
        {
            var snapshot = new DependencySnapshot(new WorkspaceFileProvider(new DocumentStore()));
            foreach (string path in paths) { snapshot.Read(path); }
            return snapshot;
        }

        [Fact]
        public void SharedAndPrivateEdgesFollowReplacementRemovalAndClear()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-index-" + Guid.NewGuid().ToString("N"));
            string shared = Path.Combine(root, "shared.hlsl"), first = Path.Combine(root, "first.hlsl"), second = Path.Combine(root, "second.hlsl");
            var store = new EntryDependencyStore(); var configuration = new object();
            store.Register("z-first", Capture(shared, first), configuration);
            store.Register("a-second", Capture(shared, second), configuration);
            store.Register("unrelated", Capture(Path.Combine(root, "other.hlsl")), configuration);
            Assert.Equal(new[] { "z-first", "a-second" }, store.AffectedBy(shared));
            Assert.Equal(new[] { "z-first" }, store.AffectedBy(first));
            Assert.Equal(new[] { "a-second" }, store.AffectedBy(second));
            store.Register("z-first", Capture(shared, second), configuration);
            Assert.Empty(store.AffectedBy(first));
            Assert.Equal(new[] { "z-first", "a-second" }, store.AffectedBy(second));
            store.Remove("z-first"); store.Remove("z-first");
            Assert.Equal(new[] { "a-second" }, store.AffectedBy(shared));
            store.Remove("a-second");
            Assert.Empty(store.AffectedBy(shared)); Assert.Empty(store.AffectedBy(second));
            store.Register("new", Capture(shared), configuration);
            Assert.Equal(new[] { "new" }, store.AffectedBy(shared));
            store.Clear();
            Assert.Empty(store.AffectedBy(shared));
            Assert.Empty(store.AffectedBy(Path.Combine(root, "other.hlsl")));
            store.Register("after-clear", Capture(shared), configuration);
            Assert.Equal(new[] { "after-clear" }, store.AffectedBy(shared));
        }

        [Fact]
        public void RegisteredReadSetGrowthIndexesExistingAndMissingPaths()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-index-growth-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string initial = Path.Combine(root, "initial.hlsl"), existing = Path.Combine(root, "existing.hlsl"), missing = Path.Combine(root, "missing.hlsl");
                File.WriteAllText(existing, "float value;");
                var snapshot = Capture(initial); var store = new EntryDependencyStore();
                store.Register("entry", snapshot, new object());
                Assert.NotNull(snapshot.Read(existing));
                Assert.Null(snapshot.Read(missing));
                snapshot.Read(Path.Combine(root, ".", "existing.hlsl"));
                Assert.Equal(new[] { "entry" }, store.AffectedBy(initial));
                Assert.Equal(new[] { "entry" }, store.AffectedBy(existing));
                Assert.Equal(new[] { "entry" }, store.AffectedBy(missing));
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void CompatibilityPreprocessingAddsEdgesToAnAlreadyRegisteredSnapshot()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-index-compatibility-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "compatibility.hlsl");
                File.WriteAllText(header, "float target;");
                var provider = new WorkspaceFileProvider(new DocumentStore());
                var snapshot = new DependencySnapshot(provider); var store = new EntryDependencyStore();
                var configuration = new IncludeConfiguration(root);
                store.Register("entry", snapshot, configuration);
                var source = ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new ShaderLab.Text.TextSnapshot("#include \"compatibility.hlsl\"", 1));
                var result = ShaderLab.LanguageServer.Analysis.PreprocessedEntry.Build(new[] { source }, new Uri(Path.Combine(root, "main.shader")).AbsoluteUri, provider, configuration, snapshot: snapshot);
                Assert.Empty(result.Limitations);
                Assert.Same(snapshot, result.Dependencies);
                Assert.Equal(new[] { "entry" }, store.AffectedBy(header));
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void SharedSnapshotObserversFollowReplacementRemovalAndClear()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-index-observers-" + Guid.NewGuid().ToString("N"));
            string initial = Path.Combine(root, "initial.hlsl"), added = Path.Combine(root, "added.hlsl"), afterRemoval = Path.Combine(root, "removed.hlsl"), afterClear = Path.Combine(root, "cleared.hlsl");
            var snapshot = Capture(initial); var store = new EntryDependencyStore(); var configuration = new object();
            store.Register("first", snapshot, configuration);
            store.Register("second", snapshot, configuration);
            snapshot.Read(added);
            Assert.Equal(new[] { "first", "second" }, store.AffectedBy(added));
            store.Remove("first");
            snapshot.Read(afterRemoval);
            Assert.Equal(new[] { "second" }, store.AffectedBy(afterRemoval));
            var replacement = Capture();
            store.Register("second", replacement, configuration);
            snapshot.Read(Path.Combine(root, "old.hlsl"));
            Assert.Empty(store.AffectedBy(Path.Combine(root, "old.hlsl")));
            Assert.Empty(store.AffectedBy(added));
            replacement.Read(added);
            Assert.Equal(new[] { "second" }, store.AffectedBy(added));
            store.Clear();
            snapshot.Read(afterClear); replacement.Read(afterClear);
            Assert.Empty(store.AffectedBy(afterClear));
            store.Register("new", replacement, configuration);
            replacement.Read(Path.Combine(root, "new.hlsl"));
            Assert.Equal(new[] { "new" }, store.AffectedBy(Path.Combine(root, "new.hlsl")));
        }

        [Fact]
        public void NewRegistrationsFollowSurvivorsRatherThanReusingRemovedOrderingSlots()
        {
            string path = Path.Combine(Path.GetTempPath(), "shaderlab-index-order-" + Guid.NewGuid().ToString("N"), "shared.hlsl");
            var snapshot = Capture(path); var store = new EntryDependencyStore(); var configuration = new object();
            store.Register("A", snapshot, configuration); store.Register("B", snapshot, configuration);
            store.Remove("A"); store.Register("C", snapshot, configuration);
            Assert.Equal(new[] { "B", "C" }, store.AffectedBy(path));
        }

        [Fact]
        public void DuplicateAndNormalizedPathsUsePlatformCaseComparison()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-index-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(root, "MixedCase.hlsl");
            string alias = Path.Combine(root, ".", "MixedCase.hlsl");
            var store = new EntryDependencyStore();
            store.Register("entry", Capture(path, alias, path), new object());
            Assert.Equal(new[] { "entry" }, store.AffectedBy(alias));
            if (OperatingSystem.IsWindows()) { Assert.Equal(new[] { "entry" }, store.AffectedBy(path.ToUpperInvariant())); }
            else { Assert.Empty(store.AffectedBy(path.ToUpperInvariant())); }
            store.Register("entry", Capture(), new object());
            Assert.Empty(store.AffectedBy(path));
        }

        [Fact]
        public void MissingCandidatesStayIndexedThroughCreationDeletionAndRecapture()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-index-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string candidate = Path.Combine(root, "missing.hlsl");
                string unobserved = Path.Combine(root, "unobserved.hlsl");
                var store = new EntryDependencyStore(); var configuration = new object();
                store.Register("entry", Capture(candidate), configuration);
                Assert.Equal(new[] { "entry" }, store.AffectedBy(candidate));
                Assert.Empty(store.AffectedBy(unobserved));
                Assert.True(store.IsCurrent("entry", configuration));
                File.WriteAllText(candidate, "float value;");
                Assert.False(store.IsCurrent("entry", configuration));
                Assert.Equal(new[] { "entry" }, store.CaptureStale(configuration));
                store.Register("entry", Capture(candidate), configuration);
                File.Delete(candidate);
                Assert.False(store.IsCurrent("entry", configuration));
                Assert.Equal(new[] { "entry" }, store.AffectedBy(candidate));
                store.Register("entry", Capture(candidate), configuration);
                Assert.True(store.IsCurrent("entry", configuration));
                File.WriteAllText(candidate, "float restored;");
                Assert.False(store.IsCurrent("entry", configuration));
                Assert.Equal(new[] { "entry" }, store.AffectedBy(candidate));
                Assert.Throws<OperationCanceledException>(() => store.CaptureStale(configuration, new CancellationToken(true)));
                Assert.Throws<OperationCanceledException>(() => store.IsCurrent("entry", configuration, new CancellationToken(true)));
                store.Register("entry", Capture(unobserved), configuration);
                Assert.Empty(store.AffectedBy(candidate));
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
