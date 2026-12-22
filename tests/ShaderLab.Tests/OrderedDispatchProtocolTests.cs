using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using ShaderLab.LanguageServer;
using ShaderLab.LanguageServer.Protocol;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class OrderedDispatchProtocolTests
    {
        [Fact]
        public async Task WireCancelInterruptsActualHlslAnalysisThenQueuedEditsResolveOnlyVersionThreeWithInputOpen()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var input = new Wire();
            using var output = new Wire();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null);
            var server = new LspServer(connection, TextWriter.Null);
            // Seed an uncached overlay: the request itself must parse and bind it, not didOpen.
            const string uri = "file:///cancel.hlsl";
            const string versionOne = "struct Old { float field; };\nOld make();\nfloat use(){ return make().field; }\n";
            const string versionTwo = "struct Middle { float field; };\nMiddle make();\nfloat use(){ return make().field; }\n";
            const string versionThree = "struct Final\n{\n    int field;\n};\nFinal make();\nint use(){ return make().field; }\n";
            server.Documents.Open(uri, "hlsl", versionOne, 1);
            var parsed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int completedBindings = 0;
            int parses = 0;
            Assert.Null(server.HlslBound);
            server.HlslBound = () => completedBindings++;
            server.HlslParsed = token =>
            {
                // Only v1 waits, after real parsing and before production binding.
                if (Interlocked.Increment(ref parses) != 1) { return; }
                parsed.TrySetResult();
                token.WaitHandle.WaitOne();
                cancelled.TrySetResult();
                // Return normally: only the production binder checkpoint may throw here.
            };
            Task run = connection.RunAsync(timeout.Token);
            try
            {
                await Send(input, Request(1, "initialize", "{}"), timeout.Token);
                Assert.Equal(1, (await Read(output, timeout.Token)).GetProperty("id").GetInt32());
                await Send(input, Notify("initialized", "{}"), timeout.Token);
                await Send(input, Request(2, "textDocument/definition", "{\"textDocument\":{\"uri\":\"file:///cancel.hlsl\"},\"position\":{\"line\":2,\"character\":27}}"), timeout.Token);
                await parsed.Task.WaitAsync(timeout.Token);
                // FIFO edits need not overtake the active analysis. Cancel must be ingested
                // past both edits while input stays open, then dispatch drains v2 before v3.
                await Send(input, Notify("textDocument/didChange", JsonSerializer.Serialize(new
                {
                    textDocument = new { uri, version = 2 },
                    contentChanges = new[] { new { text = versionTwo } }
                })), timeout.Token);
                await Send(input, Notify("textDocument/didChange", JsonSerializer.Serialize(new
                {
                    textDocument = new { uri, version = 3 },
                    contentChanges = new[] { new { text = versionThree } }
                })), timeout.Token);
                Assert.Equal(1, server.Documents.Get(uri)!.Snapshot.Version);
                Assert.Equal(versionOne, server.Documents.Get(uri)!.Snapshot.Text);
                await Send(input, Notify("$/cancelRequest", "{\"id\":2}"), timeout.Token);
                await cancelled.Task.WaitAsync(timeout.Token);
                JsonElement error = await Read(output, timeout.Token);
                Assert.Equal(2, error.GetProperty("id").GetInt32());
                Assert.Equal(-32800, error.GetProperty("error").GetProperty("code").GetInt32());
                Assert.False(error.TryGetProperty("result", out _));
                // Read both real diagnostic publications before checking completion counts:
                // the worker may already be draining edits when the cancel response arrives.
                for (int version = 2; version <= 3; version++)
                {
                    JsonElement diagnostics = await Read(output, timeout.Token);
                    Assert.Equal("textDocument/publishDiagnostics", diagnostics.GetProperty("method").GetString());
                    Assert.Equal(uri, diagnostics.GetProperty("params").GetProperty("uri").GetString());
                    Assert.Equal(version, diagnostics.GetProperty("params").GetProperty("version").GetInt32());
                }
                Assert.Equal(3, parses);
                Assert.Equal(2, completedBindings); // v2 and v3 only; cancelled v1 never bound.
                Assert.Equal(3, server.Documents.Get(uri)!.Snapshot.Version);
                Assert.Equal(versionThree, server.Documents.Get(uri)!.Snapshot.Text);
                await Send(input, Request(3, "textDocument/definition", "{\"textDocument\":{\"uri\":\"file:///cancel.hlsl\"},\"position\":{\"line\":5,\"character\":26}}"), timeout.Token);
                JsonElement usable = await Read(output, timeout.Token);
                Assert.Equal(3, usable.GetProperty("id").GetInt32());
                JsonElement definitions = usable.GetProperty("result");
                Assert.Equal(1, definitions.GetArrayLength());
                Assert.Equal(uri, definitions[0].GetProperty("uri").GetString());
                JsonElement range = definitions[0].GetProperty("range");
                Assert.Equal(2, range.GetProperty("start").GetProperty("line").GetInt32());
                Assert.Equal(8, range.GetProperty("start").GetProperty("character").GetInt32());
                Assert.Equal(2, range.GetProperty("end").GetProperty("line").GetInt32());
                Assert.Equal(13, range.GetProperty("end").GetProperty("character").GetInt32());
                Assert.Equal("field", versionThree.Split('\n')[2].Substring(8, 5));
                Assert.Equal(3, parses);
                Assert.Equal(2, completedBindings); // Final semantic query reuses v3, not v1/v2.
                await Send(input, Request(4, "shutdown", "null"), timeout.Token);
                Assert.Equal(4, (await Read(output, timeout.Token)).GetProperty("id").GetInt32());
                await Send(input, Notify("exit", "{}"), timeout.Token);
                await run.WaitAsync(timeout.Token); // Input remains open: exit must unblock ingestion.
                output.Complete();
                Assert.Null(await MessageFraming.ReadAsync(output, timeout.Token)); // No second cancellation/success.
                Assert.Equal(0, server.ExitCode);
            }
            finally { timeout.Cancel(); input.Complete(); await IgnoreCancellation(run); }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ActiveThenExitThenCancelKeepsIngestionAndLifecycleOrdered(bool invalidExit)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var input = new Wire();
            using var output = new Wire();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null);
            var server = new LspServer(connection, TextWriter.Null);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            connection.Register("hold", async (p, token) =>
            {
                entered.TrySetResult();
                using var registration = token.Register(() => cancelled.TrySetResult());
                await release.Task;
                token.ThrowIfCancellationRequested();
                return default;
            });
            Task run = connection.RunAsync(timeout.Token);
            try
            {
                await Send(input, Request(1, "initialize"), timeout.Token);
                Assert.Equal(1, (await Read(output, timeout.Token)).GetProperty("id").GetInt32());
                await Send(input, Notify("initialized", "{}"), timeout.Token);
                await Send(input, Request(2, "hold"), timeout.Token);
                await entered.Task.WaitAsync(timeout.Token);
                await Send(input, Notify("exit", invalidExit ? "false" : "{}"), timeout.Token);
                await Send(input, Notify("$/cancelRequest", "{\"id\":2}"), timeout.Token);
                await cancelled.Task.WaitAsync(timeout.Token); // Must pass the queued exit to ingest cancel.
                Assert.Equal(ServerState.Running, server.State); // Exit cannot overtake active work.
                release.TrySetResult();
                JsonElement error = await Read(output, timeout.Token);
                Assert.Equal(2, error.GetProperty("id").GetInt32());
                Assert.Equal(-32800, error.GetProperty("error").GetProperty("code").GetInt32());
                if (invalidExit)
                {
                    await Send(input, Request(3, "shutdown", "null"), timeout.Token);
                    Assert.Equal(3, (await Read(output, timeout.Token)).GetProperty("id").GetInt32());
                    Assert.Equal(ServerState.Shutdown, server.State);
                    await Send(input, Notify("exit", "{}"), timeout.Token);
                }
                await run.WaitAsync(timeout.Token); // Input remains open.
                Assert.Equal(ServerState.Exited, server.State);
                Assert.Equal(invalidExit ? 0 : 1, server.ExitCode);
                output.Complete();
                Assert.Null(await MessageFraming.ReadAsync(output, timeout.Token));
            }
            finally { timeout.Cancel(); release.TrySetResult(); input.Complete(); await IgnoreCancellation(run); }
        }

        [Fact]
        public async Task NonStoppingExitResumesIngestion()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var input = new Wire();
            using var output = new Wire();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null);
            int exits = 0;
            connection.Register("exit", (p, token) => { exits++; return Task.FromResult(default(JsonElement)); });
            connection.Register("read", (p, token) => Task.FromResult(JsonSerializer.SerializeToElement(exits)));
            await Send(input, Notify("exit", "{}"), timeout.Token);
            await Send(input, Request(1, "read"), timeout.Token);
            input.Complete();
            await connection.RunAsync(timeout.Token).WaitAsync(timeout.Token);
            Assert.Equal(1, (await Read(output, timeout.Token)).GetProperty("result").GetInt32());
        }

        [Fact]
        public async Task QueuedCancellationAndDuplicateIdsAreRegisteredBeforeDispatchAndEofDoesNotCancel()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var input = new Wire();
            using var output = new Wire();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0;
            connection.Register("hold", async (p, token) =>
            {
                entered.SetResult();
                await release.Task.WaitAsync(token);
                token.ThrowIfCancellationRequested();
                return default;
            });
            connection.Register("queued", (p, token) => { calls++; return Task.FromResult(default(JsonElement)); });
            Task run = connection.RunAsync(timeout.Token);
            try
            {
                await Send(input, Request(1, "hold"), timeout.Token);
                await entered.Task.WaitAsync(timeout.Token);
                await Send(input, Request(2, "queued"), timeout.Token);
                await Send(input, Request(2, "queued"), timeout.Token);
                await Send(input, Notify("$/cancelRequest", "{\"id\":2}"), timeout.Token);
                input.Complete();
                await input.EofObserved.Task.WaitAsync(timeout.Token); // All frames admitted, not a scheduling guess.
                release.SetResult();
                await run.WaitAsync(timeout.Token);
                Assert.True((await Read(output, timeout.Token)).TryGetProperty("result", out _));
                Assert.Equal(-32800, (await Read(output, timeout.Token)).GetProperty("error").GetProperty("code").GetInt32());
                Assert.Equal(-32600, (await Read(output, timeout.Token)).GetProperty("error").GetProperty("code").GetInt32());
                Assert.Equal(0, calls);
            }
            finally { timeout.Cancel(); release.TrySetResult(); input.Complete(); await IgnoreCancellation(run); }
        }

        [Fact]
        public async Task AsyncHandlersRemainSerializedAndEofDrainsInOrder()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var input = new Wire();
            using var output = new Wire();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int state = 0;
            connection.Register("change", async (p, token) =>
            {
                if (p.GetProperty("value").GetInt32() == 1) { await release.Task.WaitAsync(token); }
                state = p.GetProperty("value").GetInt32();
                return default;
            });
            connection.Register("read", (p, token) => Task.FromResult(JsonSerializer.SerializeToElement(state)));
            Task run = connection.RunAsync(timeout.Token);
            try
            {
                await Send(input, Notify("change", "{\"value\":1}"), timeout.Token);
                await Send(input, Notify("change", "{\"value\":2}"), timeout.Token);
                await Send(input, Request(1, "read"), timeout.Token);
                input.Complete();
                await input.EofObserved.Task.WaitAsync(timeout.Token);
                release.SetResult();
                await run.WaitAsync(timeout.Token);
                Assert.Equal(2, (await Read(output, timeout.Token)).GetProperty("result").GetInt32());
            }
            finally { timeout.Cancel(); release.TrySetResult(); input.Complete(); await IgnoreCancellation(run); }
        }

        [Fact]
        public async Task LspDocumentMutationsAndQueriesKeepWireOrder()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var input = new Wire();
            using var output = new Wire();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null);
            var server = new LspServer(connection, TextWriter.Null);
            await Send(input, Request(1, "initialize"), timeout.Token);
            await Send(input, Notify("initialized", "{}"), timeout.Token);
            await Send(input, Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"file:///ordered.shader\",\"languageId\":\"shaderlab\",\"version\":1,\"text\":\"Shader \\\"First\\\" {}\"}}"), timeout.Token);
            await Send(input, Notify("textDocument/didChange", "{\"textDocument\":{\"uri\":\"file:///ordered.shader\",\"version\":2},\"contentChanges\":[{\"text\":\"Shader \\\"Second\\\" {}\"}]}"), timeout.Token);
            await Send(input, Request(2, "textDocument/documentSymbol", "{\"textDocument\":{\"uri\":\"file:///ordered.shader\"}}"), timeout.Token);
            input.Complete();
            await connection.RunAsync(timeout.Token).WaitAsync(timeout.Token);
            Assert.Equal(2, server.Documents.Get("file:///ordered.shader")!.Snapshot.Version);
            Assert.Equal("Shader \"Second\" {}", server.Documents.Get("file:///ordered.shader")!.Snapshot.Text);
            Assert.Equal(1, (await Read(output, timeout.Token)).GetProperty("id").GetInt32());
            Assert.Equal(1, (await Read(output, timeout.Token)).GetProperty("params").GetProperty("version").GetInt32());
            Assert.Equal(2, (await Read(output, timeout.Token)).GetProperty("params").GetProperty("version").GetInt32());
            Assert.Equal("Shader \"Second\"", (await Read(output, timeout.Token)).GetProperty("result")[0].GetProperty("name").GetString());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task OverflowFailsClosedAndCancelsActiveHandler(bool bytes)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var input = new Wire();
            using var output = new Wire();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            connection.Register("hold", (p, token) =>
            {
                entered.SetResult();
                token.WaitHandle.WaitOne();
                cancelled.SetResult();
                token.ThrowIfCancellationRequested();
                return Task.FromResult(default(JsonElement));
            });
            Task run = connection.RunAsync(timeout.Token);
            try
            {
                await Send(input, Request(1, "hold"), timeout.Token);
                await entered.Task.WaitAsync(timeout.Token);
                string parameters = bytes ? "{\"padding\":\"" + new string('x', 12 * 1024 * 1024) + "\"}" : "{}";
                int count = bytes ? 3 : JsonRpcConnection.MaximumOutstandingFrames;
                for (int i = 0; i < count; i++) { await Send(input, Notify("queued", parameters), timeout.Token); }
                await Assert.ThrowsAsync<InvalidDataException>(() => run.WaitAsync(timeout.Token));
                await cancelled.Task.WaitAsync(timeout.Token);
            }
            finally { timeout.Cancel(); input.Complete(); await IgnoreCancellation(run); }
        }

        [Fact]
        public async Task ClientResponseCallbacksStayOrderedAndCompletedIdsCanBeReused()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var input = new Wire();
            using var output = new Wire();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null);
            bool registered = false;
            connection.Register("register", async (p, token) =>
            {
                await connection.RequestClientAsync("client/register", p, ok => registered = ok, token);
                return default;
            });
            connection.Register("read", (p, token) => Task.FromResult(JsonSerializer.SerializeToElement(registered)));
            Task run = connection.RunAsync(timeout.Token);
            try
            {
                await Send(input, Request(1, "register"), timeout.Token);
                JsonElement outbound = await Read(output, timeout.Token);
                Assert.Equal("client/register", outbound.GetProperty("method").GetString());
                Assert.Equal(1, (await Read(output, timeout.Token)).GetProperty("id").GetInt32());
                await Send(input, "{\"jsonrpc\":\"2.0\",\"id\":\"" + outbound.GetProperty("id").GetString() + "\",\"result\":null}", timeout.Token);
                // A different-ID barrier ensures the worker released ID 1 before reuse.
                await Send(input, Request(2, "read"), timeout.Token);
                Assert.True((await Read(output, timeout.Token)).GetProperty("result").GetBoolean());
                await Send(input, Request(1, "read"), timeout.Token);
                Assert.True((await Read(output, timeout.Token)).GetProperty("result").GetBoolean());
                input.Complete();
                await run.WaitAsync(timeout.Token);
            }
            finally { timeout.Cancel(); input.Complete(); await IgnoreCancellation(run); }
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task ClientCompletionFailuresAreContainedWithoutRespondingToResponses(bool synchronous, bool unrelatedCancellation)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var input = new Wire();
            using var output = new Wire();
            using var log = new StringWriter();
            var connection = new JsonRpcConnection(input, output, log);
            Exception Fault() => unrelatedCancellation ? new OperationCanceledException() : new InvalidOperationException("completion fault");
            connection.Register("register", async (p, token) =>
            {
                if (synchronous)
                { await connection.RequestClientAsync("client/register", p, ok => { throw Fault(); }, token); }
                else
                { await connection.RequestClientAsync("client/register", p, (ok, cancellation) => Task.FromException(Fault()), token); }
                return default;
            });
            connection.Register("read", (p, token) => Task.FromResult(default(JsonElement)));
            Task run = connection.RunAsync(timeout.Token);
            try
            {
                await Send(input, Request(1, "register"), timeout.Token);
                JsonElement outbound = await Read(output, timeout.Token);
                Assert.Equal(1, (await Read(output, timeout.Token)).GetProperty("id").GetInt32());
                await Send(input, "{\"jsonrpc\":\"2.0\",\"id\":\"" + outbound.GetProperty("id").GetString() + "\",\"result\":null}", timeout.Token);
                await Send(input, Request(2, "read"), timeout.Token);
                var response = await Read(output, timeout.Token);
                Assert.Equal(2, response.GetProperty("id").GetInt32());
                Assert.True(response.TryGetProperty("result", out _));
                input.Complete();
                await run.WaitAsync(timeout.Token);
                Assert.Contains("JSON-RPC client completion failed.", log.ToString());

            }
            finally { timeout.Cancel(); input.Complete(); output.Complete(); await IgnoreCancellation(run); }
        }

        [Fact]
        public async Task ExternalCancellationInterruptsEofDrain()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var cancel = new CancellationTokenSource();
            using var input = new Wire();
            using var output = new Wire();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            connection.Register("hold", async (p, token) =>
            {
                entered.SetResult();
                await Task.Delay(Timeout.Infinite, token);
                return default;
            });
            Task run = connection.RunAsync(cancel.Token);
            await Send(input, Request(1, "hold"), timeout.Token);
            await entered.Task.WaitAsync(timeout.Token);
            input.Complete();
            await input.EofObserved.Task.WaitAsync(timeout.Token);
            cancel.Cancel();
            await run.WaitAsync(timeout.Token);
        }

        private static string Request(int id, string method, string parameters = "{}") => "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"" + method + "\",\"params\":" + parameters + "}";
        private static string Notify(string method, string parameters) => "{\"jsonrpc\":\"2.0\",\"method\":\"" + method + "\",\"params\":" + parameters + "}";
        private static Task Send(Stream stream, string json, CancellationToken token) => MessageFraming.WriteAsync(stream, Encoding.UTF8.GetBytes(json), token);
        private static async Task<JsonElement> Read(Stream stream, CancellationToken token)
        {
            using JsonDocument document = JsonDocument.Parse((await MessageFraming.ReadAsync(stream, token))!);
            return document.RootElement.Clone();
        }
        private static async Task IgnoreCancellation(Task run)
        {
            try { await run; }
            catch (OperationCanceledException) { }
            catch (InvalidDataException) { }
        }

        // Full-duplex fixture uses two independent, framed, asynchronously readable byte streams.
        internal sealed class Wire : Stream
        {
            private readonly Channel<byte[]> chunks = Channel.CreateUnbounded<byte[]>();
            private byte[] current = Array.Empty<byte>();
            private int offset;
            public TaskCompletionSource EofObserved { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            public void Complete() => chunks.Writer.TryComplete();
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                while (offset == current.Length)
                {
                    if (!await chunks.Reader.WaitToReadAsync(cancellationToken)) { EofObserved.TrySetResult(); return 0; }
                    if (!chunks.Reader.TryRead(out byte[]? next)) { continue; }
                    current = next; offset = 0;
                }
                int length = Math.Min(buffer.Length, current.Length - offset);
                current.AsMemory(offset, length).CopyTo(buffer);
                offset += length;
                return length;
            }
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => chunks.Writer.WriteAsync(buffer.ToArray(), cancellationToken);
            public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
            public override void Flush() { }
            public override bool CanRead => true;
            public override bool CanWrite => true;
            public override bool CanSeek => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }
    }
}
