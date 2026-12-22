using System;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class WorkspaceIndexInventoryTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "shaderlab-index-" + Guid.NewGuid());
        public WorkspaceIndexInventoryTests() { Directory.CreateDirectory(root); }
        public void Dispose() { Directory.Delete(root, true); }
        private string Write(string name, string text)
        { string path = Path.Combine(root, name); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); return path; }
        private WorkspaceIndexInventoryStore Store(DocumentStore? documents = null, int maximumEntries = 4096)
        { return new WorkspaceIndexInventoryStore(new WorkspaceFileProvider(documents ?? new DocumentStore()),
            new WorkspaceIndexScope(new[] { root }, new[] { Path.Combine(root, "Cache") }), new object(), maximumEntries); }
        [Fact]
        public void EnumeratesUnopenedConsumersAndExplicitlyExcludesSubtrees()
        {
            Write("main.shader", "Shader \"X\" {}"); Write("header.hlsl", "float x;");
            Write("Cache/ignored.shader", ""); Write("CacheSibling/kept.compute", ""); Write("notes.txt", "");
            var store = Store(); var inventory = store.Rebuild();
            Assert.Equal(3, inventory.Files.Count); Assert.True(inventory.EnumerationComplete);
            Assert.True(store.IsCurrent(inventory));
            Assert.False(inventory.CreateCoverage(Array.Empty<IndexContextCoverage>()).DiscoveryComplete);
            Write("new.shader", ""); Assert.False(store.IsCurrent(inventory));
        }
        [Fact]
        public void OverlaySnapshotAndGenerationAreAuthoritative()
        {
            string path = Write("main.hlsl", "float disk;"); var documents = new DocumentStore();
            string uri = new Uri(path).AbsoluteUri; documents.Open(uri, "hlsl", "float overlay;", 1);
            var store = Store(documents); var first = store.Rebuild();
            Assert.Same(documents.Get(uri)!.Snapshot, first.Files[0].Snapshot);
            documents.Change(uri, 2, new[] { new DocumentChange("float changed;") });
            Assert.False(store.IsCurrent(first));
            var second = store.Rebuild(); Assert.NotSame(first.Generation, second.Generation);
            store.Invalidate(); Assert.Null(store.Current); Assert.False(store.IsCurrent(second));
        }
        [Fact]
        public void CancelledOrFailedBuildNeverPublishesPartialGeneration()
        {
            Write("main.hlsl", "float x;"); var store = Store(maximumEntries: 3); var first = store.Rebuild();
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => store.Rebuild(cancellation.Token)); Assert.Same(first, store.Current);
            Write("a.hlsl", ""); Write("b.hlsl", ""); Write("c.hlsl", "");
            Assert.Throws<IOException>(() => store.Rebuild()); Assert.Same(first, store.Current);
            Assert.False(store.IsCurrent(first));
        }
        [Fact]
        public void ExplicitScopeCopiesInputsAndConfigurationInvalidatesGeneration()
        {
            var roots = new[] { root }; var scope = new WorkspaceIndexScope(roots, Array.Empty<string>());
            roots[0] = Path.GetTempPath();
            Assert.Equal(root, Assert.Single(scope.Roots));
            Assert.False(scope.Contains(root + "Sibling" + Path.DirectorySeparatorChar + "other.shader"));
            var store = Store(); var first = store.Rebuild();
            store.Configure(scope, new object());
            Assert.Null(store.Current); Assert.NotSame(first.Generation, store.Generation);
            Assert.True(first.CreateCoverage(Array.Empty<IndexContextCoverage>()).Assess(store.Generation, store.Scope, store.Configuration)
                .HasFlag(IndexCoverageGap.ChangedScope | IndexCoverageGap.ChangedConfiguration | IndexCoverageGap.StaleGeneration));
        }
        [Fact]
        public void CancelledInventoryStepRetiresSuspendedEnumeration()
        {
            for (int i = 0; i < 40; i++) { Write("item" + i + ".hlsl", "float x;"); }
            using var transaction = new WorkspaceInventoryTransaction(new WorkspaceFileProvider(new DocumentStore()),
                new WorkspaceIndexScope(new[] { root }, Array.Empty<string>()));
            Assert.True(transaction.Step());
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => transaction.Step(cancellation.Token));
            Assert.Throws<ObjectDisposedException>(() => transaction.Step());
            Assert.False(transaction.Completed); Assert.Empty(transaction.Files);
        }
        [Fact]
        public void ActualMissingIncludeRemainsUnknownDependency()
        {
            string path = Write("missing.hlsl", "#include \"absent.hlsl\"\nfloat x;\n");
            var documents = new DocumentStore(); string uri = new Uri(path).AbsoluteUri;
            documents.Open(uri, "hlsl", File.ReadAllText(path), 1);
            var analysis = new DocumentAnalysis(documents.Get(uri)!);
            var dependencies = EntryDependencies.Capture(analysis, new WorkspaceFileProvider(documents), new IncludeConfiguration(root), default);
            var context = Assert.Single(AnalysisIndexCoverage.Capture(analysis, dependencies, _ => true));
            Assert.True(context.Gaps.HasFlag(IndexCoverageGap.UnknownDependency | IndexCoverageGap.ContextUnprocessed));
        }
        [Fact]
        public void RealSharedHeaderDualProgramIdentitiesRemainSeparateAndUnprocessed()
        {
            Write("shared.hlsl", "float sharedValue;\n");
            string path = Write("main.shader", "Shader \"X\" { SubShader { Pass { HLSLPROGRAM\n#define FIRST 1\n#include \"shared.hlsl\"\nfloat f(){return sharedValue;}\nENDHLSL\n} Pass { HLSLPROGRAM\n#include \"shared.hlsl\"\nfloat g(){return sharedValue;}\nENDHLSL\n} } }");
            var documents = new DocumentStore(); var provider = new WorkspaceFileProvider(documents);
            // The disk-discovered entry is parsed using its actual captured source, not an invented semantic context.
            var inventory = Store(documents).Rebuild(); var source = inventory.Files.Single(f => f.Path == path);
            documents.Open(source.Uri, "shaderlab", source.Snapshot.Text, 1);
            var analysis = new DocumentAnalysis(documents.Get(source.Uri)!);
            var dependencies = EntryDependencies.Capture(analysis, provider, new IncludeConfiguration(root), default);
            var contexts = AnalysisIndexCoverage.Capture(analysis, dependencies, _ => documents.IsCurrent(source.Uri, analysis.Source));
            Assert.Equal(2, contexts.Count);
            Assert.Same(contexts[0].Identity.Entry, contexts[1].Identity.Entry);
            Assert.NotSame(contexts[0].Identity.Program, contexts[1].Identity.Program);
            Assert.NotSame(contexts[0].Identity.Composition, contexts[1].Identity.Composition);
            Assert.NotEqual(contexts[0].Identity, contexts[1].Identity);
            Assert.All(contexts, context => Assert.True(context.Gaps.HasFlag(IndexCoverageGap.ContextUnprocessed)));
            var repeated = AnalysisIndexCoverage.Capture(analysis, dependencies, _ => true);
            Assert.Equal(contexts[0].Identity, repeated[0].Identity);
            File.WriteAllText(Path.Combine(root, "shared.hlsl"), "float changed;\n");
            Assert.True(inventory.CreateCoverage(contexts).Assess(inventory.Generation, inventory.Scope, inventory.Configuration).HasFlag(IndexCoverageGap.StaleDependency));
        }
    }
}
