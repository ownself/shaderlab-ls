using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.LanguageServer;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class WorkspaceReferenceIndexTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "shader-index-" + Guid.NewGuid());
        public WorkspaceReferenceIndexTests() { Directory.CreateDirectory(root); }
        public void Dispose() { Directory.Delete(root, true); }
        private WorkspaceReferenceIndex Index(DocumentStore documents, bool editable = true) => new(
            new WorkspaceFileProvider(documents, WorkspaceReferenceIndex.MaximumSourceCharacters),
            new WorkspaceIndexConfiguration(new WorkspaceIndexScope(new[] { root }, Array.Empty<string>()), editable ? new[] { root } : Array.Empty<string>()));
        private static void Finish(WorkspaceReferenceIndex index)
        { int steps = 0; while (index.Step(default)) { Assert.True(++steps < 20000); } Assert.True(index.Completed); }
        [Fact]
        public void UnopenedSourceUsesActualBinderIdentityAndLexicalHiding()
        {
            const string text = "float f(float p){ float x=p; {float x=p; x=x;} return x+p;}";
            string path = Path.Combine(root, "local.hlsl"); File.WriteAllText(path, text);
            var documents = new DocumentStore(); using var index = Index(documents); Finish(index);
            Assert.Equal(0, documents.Count);
            var result = index.Query(new Uri(path).AbsoluteUri, text.IndexOf("x=p", StringComparison.Ordinal), true, default);
            Assert.Equal(2, result.References.Count); // outer declaration and return; inner x does not alias.
            Assert.All(result.References, reference => Assert.True(reference.IsEditable));
            Assert.Equal(ReferenceQueryState.Partial, result.State); // standalone local path does not certify workspace closure.
            File.WriteAllText(path, text.Replace("return x+p", "return p"));
            Assert.Empty(index.Query(new Uri(path).AbsoluteUri, text.IndexOf("x=p", StringComparison.Ordinal), true, default).References);
        }
        [Fact]
        public void OverlayOnlySourceIsVersionedAndNavigationOnlyByDefault()
        {
            string uri = new Uri(Path.Combine(root, "new.hlsl")).AbsoluteUri;
            const string text = "float f(float p){return p;}";
            var documents = new DocumentStore(); documents.Open(uri, "hlsl", text, 1);
            using var index = Index(documents, false); Finish(index);
            var result = index.Query(uri, text.LastIndexOf('p'), true, default);
            Assert.Equal(2, result.References.Count); Assert.All(result.References, r => Assert.False(r.IsEditable));
            documents.Change(uri, 2, new[] { new DocumentChange(text) });
            Assert.True(index.Query(uri, text.LastIndexOf('p'), true, default).Gaps.HasFlag(IndexCoverageGap.StaleDependency));
            Assert.Empty(index.Query(uri, text.LastIndexOf('p'), true, default).References);
        }
        [Fact]
        public void MacroAndOversizedInputsRemainGapsWithoutDiscardingConfirmedLocalReferences()
        {
            File.WriteAllText(Path.Combine(root, "macro.hlsl"), "#define X p\nfloat f(float p){return X;}");
            File.WriteAllText(Path.Combine(root, "large.hlsl"), new string(' ', WorkspaceReferenceIndex.MaximumSourceCharacters + 1));
            string path = Path.Combine(root, "good.hlsl"); const string text = "float f(float p){return p;}"; File.WriteAllText(path, text);
            using var index = Index(new DocumentStore()); Finish(index);
            var result = index.Query(new Uri(path).AbsoluteUri, text.LastIndexOf('p'), false, default);
            Assert.Single(result.References);
            Assert.True(result.Gaps.HasFlag(IndexCoverageGap.Unsupported | IndexCoverageGap.BudgetExceeded));
        }
        [Fact]
        public void DeletedMovedAndNewOverlaySourcesInvalidateOrRequireNewTransaction()
        {
            string path = Path.Combine(root, "old.hlsl"); const string text = "float f(float p){return p;}";
            File.WriteAllText(path, text); var documents = new DocumentStore();
            using var first = Index(documents); Finish(first);
            string moved = Path.Combine(root, "moved.hlsl"); File.Move(path, moved);
            Assert.Empty(first.Query(new Uri(path).AbsoluteUri, text.LastIndexOf('p'), true, default).References);
            using var second = Index(documents); Finish(second);
            Assert.Equal(2, second.Query(new Uri(moved).AbsoluteUri, text.LastIndexOf('p'), true, default).References.Count);
            string newUri = new Uri(Path.Combine(root, "overlay.hlsl")).AbsoluteUri; documents.Open(newUri, "hlsl", text, 1);
            Assert.True(second.Query(new Uri(moved).AbsoluteUri, text.LastIndexOf('p'), true, default).Gaps.HasFlag(IndexCoverageGap.StaleDependency));
            using var third = Index(documents); Finish(third);
            Assert.Single(third.Query(newUri, text.LastIndexOf('p'), false, default).References);
            documents.Close(newUri);
            Assert.Empty(third.Query(newUri, text.LastIndexOf('p'), true, default).References);
        }
        [Fact]
        public void DenseTokenBudgetAndCancellationNeverExposePartialTransaction()
        {
            string path = Path.Combine(root, "dense.hlsl");
            File.WriteAllText(path, string.Concat(Enumerable.Repeat("float x;", 800)));
            using var index = Index(new DocumentStore()); Finish(index);
            Assert.True(index.Gaps.HasFlag(IndexCoverageGap.BudgetExceeded));
            Assert.Empty(index.Query(new Uri(path).AbsoluteUri, 6, true, default).References);
            using var canceled = Index(new DocumentStore()); using var token = new CancellationTokenSource(); token.Cancel();
            Assert.Throws<OperationCanceledException>(() => canceled.Step(token.Token)); Assert.False(canceled.Completed);
        }
        [Fact]
        public void EditableRootsCannotExpandSourceScope()
        {
            Assert.Throws<ArgumentException>(() => new WorkspaceIndexConfiguration(
                new WorkspaceIndexScope(new[] { root }, Array.Empty<string>()), new[] { Path.GetTempPath() }));
        }
        [Fact]
        public async Task ConfiguredServerBuildsUnopenedSourceOnIdleAndRetiresOnDisable()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var input = new OrderedDispatchProtocolTests.Wire(); using var output = new OrderedDispatchProtocolTests.Wire();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null); var server = new LspServer(connection, TextWriter.Null);
            string path = Path.Combine(root, "disk.hlsl"); const string text = "float f(float p){return p;}"; File.WriteAllText(path, text);
            connection.Register("test/status", (_, _) => { using var json = JsonDocument.Parse(server.IndexCompleted ? "true" : "false"); return Task.FromResult(json.RootElement.Clone()); });
            Task run = connection.RunAsync(timeout.Token);
            async Task Send(string method, object parameters, int? id = null)
            {
                string json = id.HasValue ? JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters, id = id.Value }) :
                    JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters });
                await MessageFraming.WriteAsync(input, Encoding.UTF8.GetBytes(json), timeout.Token);
            }
            async Task<JsonElement> Read()
            { using var json = JsonDocument.Parse((await MessageFraming.ReadAsync(output, timeout.Token))!); return json.RootElement.Clone(); }
            try
            {
                await Send("initialize", new { initializationOptions = new { workspaceIndex = new { roots = new[] { root } } } }, 1); await Read();
                await Send("initialized", new { });
                // The production slot itself signals completion by scheduling a request after it has had idle turns.
                // Request checks do not await the slot or run semantic work on the test thread.
                bool complete = false;
                for (int id = 2; id < 200 && !complete; id++)
                { await Send("test/status", new { }, id); complete = (await Read()).GetProperty("result").GetBoolean(); }
                Assert.True(complete); Assert.Equal(0, server.Documents.Count);
                var result = server.QueryIndexedReferences(new Uri(path).AbsoluteUri, text.LastIndexOf('p'), true);
                Assert.Equal(2, result.References.Count);
                await Send("textDocument/references", new { textDocument = new { uri = new Uri(path).AbsoluteUri }, position = new { line = 0, character = text.LastIndexOf('p') }, context = new { includeDeclaration = false } }, 200);
                var references = (await Read()).GetProperty("result");
                Assert.Equal(1, references.GetArrayLength());
                Assert.Equal(new Uri(path).AbsoluteUri, references[0].GetProperty("uri").GetString());
                Assert.False(references[0].TryGetProperty("gaps", out _));
                await Send("workspace/didChangeConfiguration", new { settings = new { workspaceIndex = (object?)null } });
                await Send("test/status", new { }, 201); Assert.False((await Read()).GetProperty("result").GetBoolean());
                await Send("shutdown", (object?)null!, 202); await Read(); await Send("exit", new { });
                await run.WaitAsync(timeout.Token);
            }
            finally { timeout.Cancel(); input.Complete(); try { await run; } catch (OperationCanceledException) { } }
        }
    }
}
