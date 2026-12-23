using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.LanguageServer;
using ShaderLab.LanguageServer.Protocol;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class WatchedCoalescingProtocolTests
    {
        private const string Watch = "workspace/didChangeWatchedFiles";
        private static string Changes(int index, string padding = "") => "{\"changes\":[{\"uri\":\"file:///" + index + ".hlsl\",\"type\":2,\"padding\":\"" + padding + "\"}]}";
        private static string Notify(string method, string parameters) => "{\"jsonrpc\":\"2.0\",\"method\":\"" + method + "\",\"params\":" + parameters + "}";
        private static string Request(int id, string method, string parameters = "{}") => "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"" + method + "\",\"params\":" + parameters + "}";
        private static Task Send(Stream wire, string json, CancellationToken token) => MessageFraming.WriteAsync(wire, Encoding.UTF8.GetBytes(json), token);

        [Theory]
        [InlineData("request")]
        [InlineData("textDocument/didOpen")]
        [InlineData("textDocument/didChange")]
        [InlineData("textDocument/didClose")]
        [InlineData("textDocument/didSave")]
        [InlineData("workspace/didChangeConfiguration")]
        [InlineData("other")]
        public async Task ConsecutiveWatchesMergeInOrderButNeverAcrossBarriers(string barrier)
        {
            var calls = new List<string>();
            await Queued(connection =>
            {
                connection.Register(Watch, (p, token) =>
                {
                    calls.Add(string.Join(",", p.GetProperty("changes").EnumerateArray().Select(c => c.GetProperty("uri").GetString())));
                    return Task.FromResult(default(JsonElement));
                });
                connection.Register(barrier, (p, token) => { calls.Add("barrier"); return Task.FromResult(default(JsonElement)); });
            }, Notify(Watch, Changes(1)), Notify(Watch, Changes(2)),
                barrier == "request" ? Request(2, barrier) : Notify(barrier, "{}"),
                Notify(Watch, Changes(3)), Notify(Watch, Changes(3)));
            Assert.Equal(new[] { "file:///1.hlsl,file:///2.hlsl", "barrier", "file:///3.hlsl,file:///3.hlsl" }, calls);
        }

        [Theory]
        [InlineData("{\"changes\":[]}", true)]
        [InlineData("{\"changes\":[{\"uri\":\"bad\",\"type\":\"bad\"}]}", true)]
        [InlineData("{\"changes\":[{\"uri\":\"valid\",\"type\":2},{\"uri\":null,\"type\":2}]}", true)]
        [InlineData("{\"changes\":null}", true)]
        [InlineData("{}", true)]
        [InlineData("null", false)]
        [InlineData("false", false)]
        public async Task EmptyAndMalformedNotificationsAreNotMerged(string parameters, bool reachesHandler)
        {
            var calls = new List<JsonElement>();
            await Queued(connection => connection.Register(Watch, (p, token) =>
            { calls.Add(p.Clone()); return Task.FromResult(default(JsonElement)); }),
                Notify(Watch, Changes(1)), Notify(Watch, parameters), Notify(Watch, Changes(2)));
            Assert.Equal(reachesHandler ? 3 : 2, calls.Count);
            Assert.Equal("file:///1.hlsl", calls[0].GetProperty("changes")[0].GetProperty("uri").GetString());
            Assert.Equal("file:///2.hlsl", calls[^1].GetProperty("changes")[0].GetProperty("uri").GetString());
        }

        [Fact]
        public async Task UnknownTypesAndNonFileUrisRetainFallbackEventsAndOrder()
        {
            JsonElement merged = default;
            await Queued(connection => connection.Register(Watch, (p, token) =>
            { Assert.Equal(JsonValueKind.Undefined, merged.ValueKind); merged = p.Clone(); return Task.FromResult(default(JsonElement)); }),
                Notify(Watch, Changes(1)), Notify(Watch, "{\"changes\":[{\"uri\":\"untitled:unknown\",\"type\":99}]}"));
            Assert.Equal(2, merged.GetProperty("changes").GetArrayLength());
            Assert.Equal(99, merged.GetProperty("changes")[1].GetProperty("type").GetInt32());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task MergeCountAndByteCapsLeaveRemainderForNextDispatch(bool bytes)
        {
            var counts = new List<int>();
            int count = bytes ? 3 : JsonRpcConnection.MaximumCoalescedWatchFrames + 1;
            string padding = bytes ? new string('x', 20 * 1024) : "";
            await Queued(connection => connection.Register(Watch, (p, token) =>
            { counts.Add(p.GetProperty("changes").GetArrayLength()); return Task.FromResult(default(JsonElement)); }),
                Enumerable.Range(0, count).Select(i => Notify(Watch, Changes(i, padding))).ToArray());
            Assert.Equal(bytes ? new[] { 1, 1, 1 } : new[] { JsonRpcConnection.MaximumCoalescedWatchFrames, 1 }, counts);
        }

        [Fact]
        public async Task ActualServerDispatchesOneWatchedBatchAndKeepsMalformedBatchAtomic()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-coalescing-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string include = Path.Combine(root, "shared.hlsl");
                File.WriteAllText(include, "float target;");
                string uri = new Uri(Path.Combine(root, "entry.shader")).AbsoluteUri;
                string includeUri = new Uri(include).AbsoluteUri;
                int watchedCalls = 0;
                var messages = new List<JsonElement>();
                await Queued(connection =>
                {
                    var server = new LspServer(connection, TextWriter.Null);
                    Action<string, bool>? validate = connection.BeforeDispatch;
                    connection.BeforeDispatch = (method, request) => { validate?.Invoke(method, request); if (method == Watch) { watchedCalls++; } };
                    connection.Register("mutate", (p, token) => { File.WriteAllText(include, "int target;"); return Task.FromResult(default(JsonElement)); });
                }, new[] {
                    Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = root } } })),
                    Notify("initialized", "{}"),
                    Notify("textDocument/didOpen", JsonSerializer.Serialize(new { textDocument = new { uri, languageId = "shaderlab", version = 1, text = "Shader \"T\" { HLSLINCLUDE\n#include \"shared.hlsl\"\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat f(){return target;}\nENDHLSL\n} } }" } })),
                    Request(2, "mutate"),
                    Notify(Watch, JsonSerializer.Serialize(new { changes = new[] { new { uri = includeUri, type = 2 } } })),
                    Notify(Watch, JsonSerializer.Serialize(new { changes = new[] { new { uri = includeUri, type = 1 } } })),
                    Notify(Watch, "{\"changes\":[{\"uri\":\"bad\",\"type\":\"bad\"}]}"),
                    Request(3, "shutdown", "null")
                }, messages);
                Assert.Equal(2, watchedCalls); // merged valid pair, then original invalid batch
                int mutate = messages.FindIndex(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 2);
                int shutdown = messages.FindIndex(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 3);
                JsonElement publication = Assert.Single(messages.Skip(mutate + 1).Take(shutdown - mutate - 1));
                Assert.Equal("textDocument/publishDiagnostics", publication.GetProperty("method").GetString());
                Assert.Equal(uri, publication.GetProperty("params").GetProperty("uri").GetString());
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public async Task MergedOriginalsRemainChargedWhileHandlerRunsAndOverflowStillCancels()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var input = new OrderedDispatchProtocolTests.Wire();
            using var output = new MemoryStream();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null);
            var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var admitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var watching = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            connection.Register("hold", async (p, token) =>
            {
                holding.SetResult();
                using var registration = token.Register(() => admitted.TrySetResult());
                await release.Task.WaitAsync(timeout.Token);
                return default;
            });
            connection.Register(Watch, async (p, token) =>
            {
                Assert.Equal(JsonRpcConnection.MaximumCoalescedWatchFrames, p.GetProperty("changes").GetArrayLength());
                watching.SetResult();
                // Not a token callback: leaving the handler could unregister it before it runs.
                try { await Task.Delay(Timeout.Infinite, token); }
                finally { if (token.IsCancellationRequested) { cancelled.TrySetResult(); } }
                return default;
            });
            Task run = connection.RunAsync(timeout.Token);
            try
            {
                await Send(input, Request(1, "hold"), timeout.Token);
                await holding.Task.WaitAsync(timeout.Token);
                for (int i = 0; i < JsonRpcConnection.MaximumCoalescedWatchFrames; i++)
                { await Send(input, Notify(Watch, Changes(i)), timeout.Token); }
                await Send(input, Notify("$/cancelRequest", "{\"id\":1}"), timeout.Token);
                await admitted.Task.WaitAsync(timeout.Token); // cancel ingested after every watch, input still open
                release.SetResult();
                await watching.Task.WaitAsync(timeout.Token);
                // 16 retained originals plus 49 newly admitted frames exceeds 64.
                for (int i = 0; i <= JsonRpcConnection.MaximumOutstandingFrames - JsonRpcConnection.MaximumCoalescedWatchFrames; i++)
                { await Send(input, Notify("other", "{}"), timeout.Token); }
                await Assert.ThrowsAsync<InvalidDataException>(() => run.WaitAsync(timeout.Token));
                await cancelled.Task.WaitAsync(timeout.Token);
            }
            finally
            {
                timeout.Cancel(); release.TrySetResult(); input.Complete();
                try { await run; } catch (OperationCanceledException) { } catch (InvalidDataException) { }
            }
        }

        private static Task Queued(Action<JsonRpcConnection> setup, params string[] frames) => Queued(setup, frames, null);
        private static async Task Queued(Action<JsonRpcConnection> setup, string[] frames, List<JsonElement>? messages)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var input = new OrderedDispatchProtocolTests.Wire();
            using var output = new MemoryStream();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            // The blocker is a fixture-only envelope, outside the server lifecycle gate.
            connection.Register("hold", async (p, token) => { entered.SetResult(); await release.Task.WaitAsync(token); return default; });
            setup(connection);
            Action<string, bool>? dispatch = connection.BeforeDispatch;
            connection.BeforeDispatch = (method, request) => { if (method != "hold") { dispatch?.Invoke(method, request); } };
            Task run = connection.RunAsync(timeout.Token);
            try
            {
                await Send(input, Request(900, "hold"), timeout.Token);
                await entered.Task.WaitAsync(timeout.Token);
                foreach (string frame in frames) { await Send(input, frame, timeout.Token); }
                input.Complete();
                await input.EofObserved.Task.WaitAsync(timeout.Token); // all envelopes admitted before release
                release.SetResult();
                await run.WaitAsync(timeout.Token);
                if (messages != null)
                {
                    output.Position = 0;
                    while (await MessageFraming.ReadAsync(output, timeout.Token) is byte[] body)
                    { using JsonDocument document = JsonDocument.Parse(body); messages.Add(document.RootElement.Clone()); }
                }
            }
            finally { timeout.Cancel(); release.TrySetResult(); input.Complete(); try { await run; } catch (OperationCanceledException) { } }
        }
    }
}
