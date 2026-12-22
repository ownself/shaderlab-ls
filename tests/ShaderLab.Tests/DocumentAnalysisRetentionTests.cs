using System;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class DocumentAnalysisRetentionTests
    {
        private static OpenDocument Open(DocumentStore documents, string name, string text = "float value;")
        {
            string uri = "file:///" + name + ".hlsl";
            documents.Open(uri, "hlsl", text, 1);
            return documents.Get(uri)!;
        }

        [Fact]
        public void EntryLimitUsesLeastRecentlyUsedAndDoesNotMutateHeldViews()
        {
            var documents = new DocumentStore();
            var a = Open(documents, "a"); var b = Open(documents, "b"); var c = Open(documents, "c");
            var store = new DocumentAnalysisStore(2, 1000);
            var removed = new System.Collections.Generic.List<string>(); store.Removed = removed.Add;
            var first = store.GetOrAnalyze(a); var second = store.GetOrAnalyze(b);
            Assert.Same(first, store.GetOrAnalyze(a));
            store.GetOrAnalyze(c);
            Assert.Equal(new[] { b.Uri }, removed);
            Assert.False(store.Retains(second)); Assert.NotNull(second.HlslSemantics);
            Assert.Same(first, store.GetOrAnalyze(a));
            Assert.NotSame(second.Hlsl, store.GetOrAnalyze(b).Hlsl);
            Assert.Equal(2, store.RetainedCount);
            Assert.Equal(a.Snapshot.Length + b.Snapshot.Length, store.RetainedHostUnits);
        }

        [Fact]
        public void HostUnitsEvictAndReplacementRemoveClearReleaseExactAccounting()
        {
            var documents = new DocumentStore(); var a = Open(documents, "a"); var b = Open(documents, "b");
            var store = new DocumentAnalysisStore(10, a.Snapshot.Length + b.Snapshot.Length - 1);
            var first = store.GetOrAnalyze(a); store.GetOrAnalyze(b);
            Assert.False(store.Retains(first)); Assert.Equal(b.Snapshot.Length, store.RetainedHostUnits);
            documents.Change(b.Uri, 2, new[] { new DocumentChange("float b; float c;") });
            var changed = store.GetOrAnalyze(documents.Get(b.Uri)!);
            Assert.Equal(changed.Source.Length, store.RetainedHostUnits);
            store.InvalidateAttachments(b.Uri); store.InvalidateAllAttachments();
            Assert.Equal(changed.Source.Length, store.RetainedHostUnits);
            store.Remove(b.Uri); Assert.Equal(0, store.RetainedHostUnits); Assert.Equal(0, store.RetainedCount);
            store.GetOrAnalyze(a); store.Clear(); store.Clear();
            Assert.Equal(0, store.RetainedHostUnits); Assert.Equal(0, store.RetainedCount);
        }

        [Theory]
        [InlineData(0, 1000)]
        [InlineData(5, 1)]
        public void NonadmittedAnalysisIsCompleteAndNeverReused(int entries, long units)
        {
            var documents = new DocumentStore();
            var document = Open(documents, "large", "struct S {float field;}; float use(S s){return s.wrong;}");
            var store = new DocumentAnalysisStore(entries, units);
            var first = store.GetOrAnalyze(document);
            Assert.NotNull(first.HlslSemantics);
            var capture = EntryDependencies.Capture(first, new WorkspaceFileProvider(documents),
                new IncludeConfiguration(System.IO.Path.GetTempPath()), CancellationToken.None);
            Assert.Single(first.RoutedEntries);
            Assert.NotNull(first.Guarded);
            Assert.True(capture.Snapshot.IsCurrent());
            Assert.Null(first.Limitation); Assert.False(store.Retains(first));
            Assert.NotSame(first.Hlsl, store.GetOrAnalyze(document).Hlsl);
            Assert.Equal(0, store.RetainedCount); Assert.Equal(0, store.RetainedHostUnits);
        }

        [Fact]
        public void OversizedReplacementReleasesOldSameUriAndReturnsUsableView()
        {
            var documents = new DocumentStore(); var document = Open(documents, "replace");
            var store = new DocumentAnalysisStore(2, 20);
            var first = store.GetOrAnalyze(document);
            documents.Change(document.Uri, 2, new[] { new DocumentChange("float longerReplacementName;") });
            var replacement = store.GetOrAnalyze(documents.Get(document.Uri)!);
            Assert.NotNull(replacement.HlslSemantics); Assert.False(store.Retains(replacement));
            Assert.False(store.Retains(first)); Assert.NotNull(first.HlslSemantics);
            Assert.Equal(0, store.RetainedCount); Assert.Equal(0, store.RetainedHostUnits);
        }

        [Fact]
        public void OversizedAndCancelledMissDoNotEvictExistingEntriesOrChangeRecency()
        {
            var documents = new DocumentStore(); var a = Open(documents, "a"); var b = Open(documents, "b");
            var c = Open(documents, "c"); var large = Open(documents, "large", new string(' ', 100) + "float x;");
            var store = new DocumentAnalysisStore(2, 100);
            var first = store.GetOrAnalyze(a); var second = store.GetOrAnalyze(b);
            Assert.NotNull(store.GetOrAnalyze(large).Hlsl); Assert.True(store.Retains(first)); Assert.True(store.Retains(second));
            using var cancellation = new CancellationTokenSource();
            store.HlslParsed = token => { cancellation.Cancel(); token.ThrowIfCancellationRequested(); };
            Assert.Throws<OperationCanceledException>(() => store.GetOrAnalyze(c, cancellation.Token));
            Assert.True(store.Retains(first)); Assert.True(store.Retains(second));
            store.HlslParsed = null; store.GetOrAnalyze(c);
            Assert.False(store.Retains(first)); Assert.True(store.Retains(second));
        }
    }
}
