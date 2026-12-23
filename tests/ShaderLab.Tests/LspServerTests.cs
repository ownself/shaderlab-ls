using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.LanguageServer;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed partial class LspServerTests
    {
        [Fact]
        public async Task LifecycleEnforcesOrderingAndAdvertisesImplementedFeatures()
        {
            Session session = await Run(
                Request(1, "unknown"),
                "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"initialize\",\"params\":{}}",
                Request(3, "initialize", "{}"),
                Request(4, "unknown"),
                Notify("initialized", "{}"),
                Request(5, "unknown"),
                Request(6, "shutdown", "null"),
                Request(7, "unknown"),
                Notify("exit"));
            Assert.Equal(ServerState.Exited, session.Server.State);
            Assert.Equal(0, session.Server.ExitCode);
            Assert.Equal(-32002, Error(session.Messages[0]));
            JsonElement capabilities = session.Messages[1].GetProperty("result").GetProperty("capabilities");
            Assert.Matches(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$", LspServer.Version);
            Assert.Equal(LspServer.Version, session.Messages[1].GetProperty("result").GetProperty("serverInfo").GetProperty("version").GetString());
            Assert.Equal("utf-16", capabilities.GetProperty("positionEncoding").GetString());
            Assert.Equal(2, capabilities.GetProperty("textDocumentSync").GetProperty("change").GetInt32());
            Assert.True(capabilities.GetProperty("documentSymbolProvider").GetBoolean());
            Assert.True(capabilities.GetProperty("hoverProvider").GetBoolean());
            Assert.False(capabilities.GetProperty("completionProvider").GetProperty("resolveProvider").GetBoolean());
            Assert.Equal(".", capabilities.GetProperty("completionProvider").GetProperty("triggerCharacters")[0].GetString());
            Assert.Equal(-32600, Error(session.Messages[2]));
            Assert.Equal(-32002, Error(session.Messages[3]));
            Assert.Equal(-32601, Error(session.Messages[4]));
            Assert.Equal(JsonValueKind.Null, session.Messages[5].GetProperty("result").ValueKind);
            Assert.Equal(-32600, Error(session.Messages[6]));
        }

        [Fact]
        public async Task InvalidInitializationDoesNotChangeStateAndPrematureExitFails()
        {
            Session session = await Run(Request(1, "initialize", "[]"), Notify("exit"));
            Assert.Equal(-32602, Error(session.Messages[0]));
            Assert.Equal(1, session.Server.ExitCode);
        }

        [Fact]
        public async Task ShutdownWithoutExitAndEofAreNotCleanExit()
        {
            Session session = await Run(Request(1, "initialize", "{}"), Request(2, "shutdown"));
            Assert.Equal(ServerState.Shutdown, session.Server.State);
            Assert.Equal(1, session.Server.ExitCode);
        }

        [Fact]
        public async Task DocumentProtocolSupportsSequentialEditsAndKeepsDocumentsIsolated()
        {
            Session session = await Run(
                Request(1, "initialize", "{}"), Notify("initialized", "{}"),
                Open("file:///a.shader", "ab\r\n中文😀\nend", 1),
                Open("untitled:other", "untouched", 1),
                Notify("textDocument/didChange", "{\"textDocument\":{\"uri\":\"file:///a.shader\",\"version\":2},\"contentChanges\":[{\"range\":{\"start\":{\"line\":0,\"character\":1},\"end\":{\"line\":1,\"character\":1}},\"text\":\"X\\nY\"},{\"range\":{\"start\":{\"line\":1,\"character\":1},\"end\":{\"line\":1,\"character\":4}},\"text\":\"!\"}]}"));
            Assert.Equal("aX\nY!\nend", session.Server.Documents.Get("file:///a.shader")!.Snapshot.Text);
            Assert.Equal(2, session.Server.Documents.Get("file:///a.shader")!.Snapshot.Version);
            Assert.Equal("untouched", session.Server.Documents.Get("untitled:other")!.Snapshot.Text);
            Assert.Single(session.Messages.FindAll(m => m.TryGetProperty("id", out _)));
        }

        [Fact]
        public async Task BadNotificationsDoNotMutateStateAndCloseRemovesOverlay()
        {
            Session session = await Run(Request(1, "initialize", "{}"), Notify("initialized", "{}"),
                Open("file:///a", "initial", 3), Open("file:///a", "duplicate", 4),
                Notify("textDocument/didChange", "{\"textDocument\":{\"uri\":\"file:///a\",\"version\":3},\"contentChanges\":[{\"text\":\"stale\"}]}"),
                Notify("textDocument/didChange", "{\"textDocument\":{\"uri\":\"file:///a\",\"version\":4},\"contentChanges\":[{\"text\":\"partial\"},{\"range\":{\"start\":{\"line\":8,\"character\":0},\"end\":{\"line\":8,\"character\":0}},\"text\":\"bad\"}]}"),
                Notify("textDocument/didClose", "{\"textDocument\":{\"uri\":\"file:///missing\"}}"),
                Notify("textDocument/didChange", "{\"textDocument\":{\"uri\":\"file:///missing\",\"version\":1},\"contentChanges\":[]}"));
            Assert.Equal("initial", session.Server.Documents.Get("file:///a")!.Snapshot.Text);
            Assert.Equal(3, session.Server.Documents.Get("file:///a")!.Snapshot.Version);
            Assert.Contains("Rejected", session.Log);
            Session closed = await Run(Request(1, "initialize", "{}"), Notify("initialized", "{}"),
                Open("file:///a", "x", 1), Notify("textDocument/didClose", "{\"textDocument\":{\"uri\":\"file:///a\"}}"));
            Assert.Equal(0, closed.Server.Documents.Count);
        }

        [Fact]
        public void DocumentStoreSupportsFullReplacementClampingAndSnapshotIdentity()
        {
            DocumentStore documents = new DocumentStore();
            documents.Open("file:///a", "shaderlab", "old\r\n", 1);
            TextSnapshot captured = documents.Get("file:///a")!.Snapshot;
            Assert.True(documents.IsCurrent("file:///a", captured));
            documents.Change("file:///a", 2, new[] {
                new DocumentChange("中😀\n"),
                new DocumentChange("!", new TextPosition(0, 999), new TextPosition(0, 999))
            });
            Assert.Equal("中😀!\n", documents.Get("file:///a")!.Snapshot.Text);
            Assert.False(documents.IsCurrent("file:///a", captured));
            Assert.Equal("old\r\n", captured.Text);
            documents.Change("file:///a", 3, Array.Empty<DocumentChange>());
            Assert.Equal(3, documents.Get("file:///a")!.Snapshot.Version);
            documents.Close("file:///a");
            Assert.False(documents.IsCurrent("file:///a", captured));
            Assert.Throws<ArgumentException>(() => documents.Open("relative", "shaderlab", "", 1));
        }

        [Fact]
        public async Task CancellationReachesActiveHandlerAndProducesStandardError()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var input = new OrderedDispatchProtocolTests.Wire();
            using var output = new OrderedDispatchProtocolTests.Wire();
            JsonRpcConnection connection = new JsonRpcConnection(input, output, TextWriter.Null);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool cancelled = false;
            connection.Register("slow", async (parameters, token) =>
            {
                started.SetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) { cancelled = true; throw; }
                return default;
            });
            Task run = connection.RunAsync(timeout.Token);
            try
            {
                await Frame(input, Request(1, "slow"));
                await started.Task.WaitAsync(timeout.Token);
                await Frame(input, Notify("$/cancelRequest", "{\"id\":1}"));
                // Keep input open until the active handler has returned its cancellation error.
                using JsonDocument response = JsonDocument.Parse((await MessageFraming.ReadAsync(output, timeout.Token))!);
                Assert.Equal(-32800, Error(response.RootElement));
                Assert.True(cancelled);
                input.Complete();
                await run.WaitAsync(timeout.Token);
            }
            finally
            {
                timeout.Cancel();
                input.Complete();
                try { await run; }
                catch (OperationCanceledException) { }
            }
        }

        [Fact]
        public async Task RealProcessCompletesLifecycleAndExitsWithoutWaitingForEof()
        {
            ProcessStartInfo start = new ProcessStartInfo("dotnet")
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                UseShellExecute = false
            };
            start.ArgumentList.Add("exec");
            start.ArgumentList.Add("--runtimeconfig");
            start.ArgumentList.Add(Path.ChangeExtension(typeof(LspServerTests).Assembly.Location, ".runtimeconfig.json"));
            start.ArgumentList.Add(typeof(LspServer).Assembly.Location);
            start.ArgumentList.Add("--stdio"); // As sent by vscode-languageclient.
            using Process process = Process.Start(start)!;
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            Task<string> errors = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await Frame(process.StandardInput.BaseStream, Request(1, "initialize", "{}"));
                using JsonDocument initialized = JsonDocument.Parse((await MessageFraming.ReadAsync(process.StandardOutput.BaseStream, timeout.Token))!);
                Assert.True(initialized.RootElement.TryGetProperty("result", out _));
                await Frame(process.StandardInput.BaseStream, Notify("initialized", "{}"));
                await Frame(process.StandardInput.BaseStream, Open("file:///example.shader", "中文😀", 1));
                await Frame(process.StandardInput.BaseStream, Notify("textDocument/didClose", "{\"textDocument\":{\"uri\":\"file:///example.shader\"}}"));
                await Frame(process.StandardInput.BaseStream, Request(2, "shutdown"));
                // The server now publishes diagnostics on open and clears them on close.
                using JsonDocument opened = JsonDocument.Parse((await MessageFraming.ReadAsync(process.StandardOutput.BaseStream, timeout.Token))!);
                Assert.Equal("textDocument/publishDiagnostics", opened.RootElement.GetProperty("method").GetString());
                using JsonDocument cleared = JsonDocument.Parse((await MessageFraming.ReadAsync(process.StandardOutput.BaseStream, timeout.Token))!);
                Assert.Equal(0, cleared.RootElement.GetProperty("params").GetProperty("diagnostics").GetArrayLength());
                using JsonDocument shutdown = JsonDocument.Parse((await MessageFraming.ReadAsync(process.StandardOutput.BaseStream, timeout.Token))!);
                Assert.Equal(JsonValueKind.Null, shutdown.RootElement.GetProperty("result").ValueKind);
                await Frame(process.StandardInput.BaseStream, Notify("exit"));
                // Do not close stdin: Console's pending OS reads may ignore cancellation.
                // The process-owned background stdin bridge may remain blocked until process
                // termination; completion must not rely on read cancellation or client EOF.
                await process.WaitForExitAsync(timeout.Token);
                Assert.Equal(0, process.ExitCode);
                Assert.Equal("", await errors);
            }
            finally { if (!process.HasExited) { process.Kill(true); } }
        }

        private static int Error(JsonElement message) { return message.GetProperty("error").GetProperty("code").GetInt32(); }
        private static string Request(int id, string method, string? parameters = null)
        {
            return "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"" + method + "\"" + (parameters == null ? "" : ",\"params\":" + parameters) + "}";
        }
        private static string Notify(string method, string? parameters = null)
        {
            return "{\"jsonrpc\":\"2.0\",\"method\":\"" + method + "\"" + (parameters == null ? "" : ",\"params\":" + parameters) + "}";
        }
        private static string Open(string uri, string text, int version)
        {
            // JsonEncodedText uses UTF-8 escaping without reflection serialization.
            return Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"" + uri + "\",\"languageId\":\"shaderlab\",\"version\":" + version + ",\"text\":\"" + JsonEncodedText.Encode(text).ToString() + "\"}}");
        }
        private static Task Frame(Stream stream, string json)
        {
            return MessageFraming.WriteAsync(stream, Encoding.UTF8.GetBytes(json), CancellationToken.None);
        }
        private static Task<Session> Run(params string[] messages)
        {
            return Run(null, messages);
        }
        private static async Task<Session> Run(Action<JsonRpcConnection>? configure, params string[] messages)
        {
            using MemoryStream input = new MemoryStream();
            foreach (string message in messages) { await Frame(input, message); }
            input.Position = 0;
            using MemoryStream output = new MemoryStream();
            using StringWriter log = new StringWriter();
            JsonRpcConnection connection = new JsonRpcConnection(input, output, log);
            // Publication order must not depend on how fast this machine analyzes a document.
            LspServer server = new LspServer(connection, log) { DeferDiagnosticsAfterCaptureMs = long.MaxValue };
            configure?.Invoke(connection);
            await connection.RunAsync(CancellationToken.None);
            output.Position = 0;
            List<JsonElement> responses = new List<JsonElement>();
            byte[]? body;
            while ((body = await MessageFraming.ReadAsync(output, CancellationToken.None)) != null)
            {
                using JsonDocument response = JsonDocument.Parse(body);
                responses.Add(response.RootElement.Clone());
            }
            return new Session(server, responses, log.ToString());
        }
        private sealed class Session
        {
            public Session(LspServer server, List<JsonElement> messages, string log) { Server = server; Messages = messages; Log = log; }
            public LspServer Server { get; }
            public List<JsonElement> Messages { get; }
            public string Log { get; }
        }
    }
}
