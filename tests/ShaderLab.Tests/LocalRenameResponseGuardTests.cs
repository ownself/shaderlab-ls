using System;
using System.IO;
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
    public sealed class LocalRenameResponseGuardTests
    {
        [Theory]
        [InlineData("version", false)]
        [InlineData("snapshot", false)]
        [InlineData("close", false)]
        [InlineData("reopen", false)]
        [InlineData("configuration", false)]
        [InlineData("analysisProfile", false)]
        [InlineData("dependency", false)]
        [InlineData("cancel", false)]
        [InlineData("version", true)]
        [InlineData("configuration", true)]
        [InlineData("analysisProfile", true)]
        [InlineData("dependency", true)]
        public async Task RealHandlerRejectsLateMutationInsideOutputGateAndValidatorDoesNotLeak(string race, bool prepare)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var input = new OrderedDispatchProtocolTests.Wire(); using var output = new GateOutput();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null);
            var analyses = new DocumentAnalysisStore(); var server = new LspServer(connection, TextWriter.Null, analyses);
            const string uri = "file:///rename-race.shader";
            string text = LocalRenameProviderTests.Shader("float f(float value){return value;}");
            int line = 1, character = "float f(float ".Length;
            string path = Path.GetTempFileName(); File.WriteAllText(path, "before");
            int id = 0;
            async Task Send(string method, object parameters, int? request = null)
            {
                string json = request.HasValue ? JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters, id = request.Value }) :
                    JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters });
                await MessageFraming.WriteAsync(input, Encoding.UTF8.GetBytes(json), timeout.Token);
            }
            async Task<JsonElement> Read(int request)
            {
                while (true)
                {
                    using var json = JsonDocument.Parse((await MessageFraming.ReadAsync(output.Wire, timeout.Token))!);
                    if (json.RootElement.TryGetProperty("id", out var found) && found.GetInt32() == request) { return json.RootElement.Clone(); }
                }
            }
            async Task<JsonElement> Request(string method, object parameters)
            { int request = ++id; await Send(method, parameters, request); return await Read(request); }
            object Query(string name = "renamed") => new { textDocument = new { uri }, position = new { line, character }, newName = name };
            Task run = connection.RunAsync(timeout.Token);
            Task? occupying = null;
            Task? profileSwitch = null;
            try
            {
                await Request("initialize", new { }); await Send("initialized", new { });
                await Send("textDocument/didOpen", new { textDocument = new { uri, languageId = "shaderlab", version = 17, text } });
                Assert.True((await Request("textDocument/prepareRename", Query())).TryGetProperty("result", out _));
                var dependency = new DependencySnapshot(new WorkspaceFileProvider(server.Documents)); dependency.Read(path);
                analyses.GetOrAnalyze(server.Documents.Get(uri)!).DependencySnapshot = dependency;
                var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var cancellationObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                CancellationTokenRegistration registration = default;
                server.RenameProposalPrepared = (_, requestToken) =>
                {
                    registration = requestToken.Register(() => cancellationObserved.TrySetResult());
                    prepared.SetResult();
                };
                output.Armed = true;
                using var notification = JsonDocument.Parse("{}");
                occupying = connection.NotifyAsync("test/occupy", notification.RootElement, timeout.Token);
                await output.Entered.Task.WaitAsync(timeout.Token);
                int request = ++id; await Send(prepare ? "textDocument/prepareRename" : "textDocument/rename", Query(), request);
                await prepared.Task.WaitAsync(timeout.Token);
                // Handler has finished building the proposal, but the real connection's
                // output semaphore is occupied. Mutations cannot be hidden by pre-gate checks.
                switch (race)
                {
                    case "version": server.Documents.Change(uri, 18, Array.Empty<DocumentChange>()); break;
                    case "snapshot": server.Documents.Change(uri, 18, new[] { new DocumentChange(text.Replace("return value", "return 1", StringComparison.Ordinal)) }); break;
                    case "close": server.Documents.Close(uri); break;
                    case "reopen": server.Documents.Close(uri); server.Documents.Open(uri, "shaderlab", text, 17); break;
                    case "configuration":
                        using (var settings = JsonDocument.Parse("{\"diagnostics\":false}")) { Assert.True(server.ApplyConfiguration(settings.RootElement)); }
                        break;
                    case "analysisProfile":
                        using (var command = JsonDocument.Parse("{\"arguments\":[\"vulkan\"]}")) { profileSwitch = server.SetAnalysisProfile(command.RootElement, timeout.Token); }
                        break;
                    case "dependency": File.WriteAllText(path, "after changed"); break;
                    case "cancel":
                        await Send("$/cancelRequest", new { id = request });
                        // Wait on the actual request token, not a sleep/queue-order guess.
                        break;
                }
                if (race == "cancel")
                {
                    // Cancellation is ingested independently while output is blocked.
                    // A later frame is unnecessary: observing the captured request token is deterministic.
                    await cancellationObserved.Task.WaitAsync(timeout.Token);
                }
                output.Release.TrySetResult(); await occupying;
                if (profileSwitch != null) { await profileSwitch; }
                var response = await Read(request);
                Assert.Equal(race == "cancel" ? -32800 : -32801, response.GetProperty("error").GetProperty("code").GetInt32());
                Assert.False(response.TryGetProperty("result", out _));
                registration.Dispose(); server.RenameProposalPrepared = null;
                // Failed/cancelled request's validator must not contaminate an invalid
                // request, unrelated query, or the next freshly versioned rename.
                Assert.Equal(-32602, (await Request("textDocument/rename", Query("return"))).GetProperty("error").GetProperty("code").GetInt32());
                var symbols = await Request("textDocument/documentSymbol", new { textDocument = new { uri } });
                if (race == "close") { Assert.Equal(-32602, symbols.GetProperty("error").GetProperty("code").GetInt32()); }
                else { Assert.True(symbols.TryGetProperty("result", out _)); }
                if (server.Documents.Get(uri) != null) { server.Documents.Close(uri); }
                server.Documents.Open(uri, "shaderlab", text, 29);
                var next = (await Request("textDocument/rename", Query())).GetProperty("result").GetProperty("documentChanges");
                Assert.Equal(29, next[0].GetProperty("textDocument").GetProperty("version").GetInt32());
                Assert.Equal(text, server.Documents.Get(uri)!.Snapshot.Text);
            }
            finally
            {
                server.RenameProposalPrepared = null; output.Release.TrySetResult(); input.Complete();
                if (occupying != null) { await occupying.WaitAsync(timeout.Token); }
                await run.WaitAsync(timeout.Token); File.Delete(path);
            }

        }

        private sealed class GateOutput : Stream
        {
            internal OrderedDispatchProtocolTests.Wire Wire { get; } = new();
            internal bool Armed { get; set; }
            internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (Armed) { Armed = false; Entered.SetResult(); await Release.Task.WaitAsync(cancellationToken); }
                await Wire.WriteAsync(buffer, cancellationToken);
            }
            public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
            public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }
    }
}
