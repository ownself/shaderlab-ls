using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.LanguageServer;
using System.Text;
using Xunit;
using ShaderLab.Workspaces;

namespace ShaderLab.Tests
{
    public sealed class NotificationGuardTests
    {
        [Fact]
        public async Task AnalysisProfileSwitchDropsRealQueuedDiagnosticsAtUnchangedVersion()
        {
            using var input = new MemoryStream(); using var output = new BlockingOutput();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null);
            var server = new LspServer(connection, TextWriter.Null);
            const string uri = "file:///profile-race.shader";
            server.Documents.Open(uri, "shaderlab", "Shader \"A\" {}", 7);
            using var empty = JsonDocument.Parse("{}");
            Task occupying = connection.NotifyAsync("occupy", empty.RootElement, CancellationToken.None);
            await output.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Task stale = server.Publish(uri, CancellationToken.None);
            using var command = JsonDocument.Parse("{\"arguments\":[\"vulkan\"]}");
            Task switched = server.SetAnalysisProfile(command.RootElement, CancellationToken.None);
            output.Release.TrySetResult();
            await Task.WhenAll(occupying, stale, switched).WaitAsync(TimeSpan.FromSeconds(5));
            output.Position = 0;
            using var first = JsonDocument.Parse((await MessageFraming.ReadAsync(output, CancellationToken.None))!);
            Assert.Equal("occupy", first.RootElement.GetProperty("method").GetString());
            using var current = JsonDocument.Parse((await MessageFraming.ReadAsync(output, CancellationToken.None))!);
            Assert.Equal("textDocument/publishDiagnostics", current.RootElement.GetProperty("method").GetString());
            Assert.Equal(7, current.RootElement.GetProperty("params").GetProperty("version").GetInt32());
            Assert.Null(await MessageFraming.ReadAsync(output, CancellationToken.None));
        }

        [Fact]
        public async Task QueuedPublicationSeesDependenciesAddedAfterItWasQueued()
        {
            string path = Path.Combine(Path.GetTempPath(), "shaderlab-lazy-gate-" + Guid.NewGuid().ToString("N") + ".hlsl");
            try
            {
                File.WriteAllText(path, "captured");
                var snapshot = new DependencySnapshot(new WorkspaceFileProvider(new DocumentStore()));
                using MemoryStream input = new MemoryStream(); using BlockingOutput output = new BlockingOutput();
                var connection = new JsonRpcConnection(input, output, TextWriter.Null);
                using JsonDocument payload = JsonDocument.Parse("{}");
                Task first = connection.NotifyAsync("first", payload.RootElement, CancellationToken.None);
                await output.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Task queued = connection.NotifyAsync("stale", payload.RootElement, CancellationToken.None, () => snapshot.IsCurrent());
                snapshot.Read(path); File.WriteAllText(path, "changed");
                output.Release.TrySetResult();
                await Task.WhenAll(first, queued).WaitAsync(TimeSpan.FromSeconds(5));
                output.Position = 0;
                Assert.NotNull(await MessageFraming.ReadAsync(output, CancellationToken.None));
                Assert.Null(await MessageFraming.ReadAsync(output, CancellationToken.None));
            }
            finally { File.Delete(path); }
        }
        [Fact]
        public async Task QueuedNotificationChecksValidityAfterOutputGateOpens()
        {
            using MemoryStream input = new MemoryStream();
            using BlockingOutput output = new BlockingOutput();
            JsonRpcConnection connection = new JsonRpcConnection(input, output, TextWriter.Null);
            using JsonDocument payload = JsonDocument.Parse("{}");
            Task first = connection.NotifyAsync("first", payload.RootElement, CancellationToken.None);
            await output.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            bool current = true;
            Task stale = connection.NotifyAsync("stale", payload.RootElement, CancellationToken.None, () => current);
            current = false;
            output.Release.TrySetResult();
            await Task.WhenAll(first, stale).WaitAsync(TimeSpan.FromSeconds(5));
            output.Position = 0;
            using JsonDocument result = JsonDocument.Parse((await MessageFraming.ReadAsync(output, CancellationToken.None))!);
            Assert.Equal("first", result.RootElement.GetProperty("method").GetString());
            Assert.Null(await MessageFraming.ReadAsync(output, CancellationToken.None));
        }

        [Fact]
        public async Task QueuedDependencyPublicationIsDroppedAfterDiskChanges()
        {
            string path = Path.Combine(Path.GetTempPath(), "shaderlab-gate-" + Guid.NewGuid().ToString("N") + ".hlsl");
            try
            {
                File.WriteAllText(path, "before");
                var snapshot = new DependencySnapshot(new WorkspaceFileProvider(new DocumentStore())); snapshot.Read(path);
                using MemoryStream input = new MemoryStream(); using BlockingOutput output = new BlockingOutput();
                var connection = new JsonRpcConnection(input, output, TextWriter.Null);
                using JsonDocument payload = JsonDocument.Parse("{}");
                Task first = connection.NotifyAsync("first", payload.RootElement, CancellationToken.None);
                await output.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Task stale = connection.NotifyAsync("publishDiagnostics", payload.RootElement, CancellationToken.None, () => snapshot.IsCurrent());
                File.WriteAllText(path, "after"); output.Release.TrySetResult();
                await Task.WhenAll(first, stale).WaitAsync(TimeSpan.FromSeconds(5)); output.Position = 0;
                Assert.NotNull(await MessageFraming.ReadAsync(output, CancellationToken.None));
                Assert.Null(await MessageFraming.ReadAsync(output, CancellationToken.None));
            }
            finally { File.Delete(path); }
        }
        [Fact]
        public async Task ConnectionCancellationReleasesBlockedDiagnosticPublication()
        {
            using MemoryStream input = new MemoryStream();
            foreach (string message in new[]
            {
                "{\"jsonrpc\":\"2.0\",\"method\":\"initialize\",\"id\":1,\"params\":{}}",
                "{\"jsonrpc\":\"2.0\",\"method\":\"initialized\",\"params\":{}}",
                "{\"jsonrpc\":\"2.0\",\"method\":\"textDocument/didOpen\",\"params\":{\"textDocument\":{\"uri\":\"file:///a.shader\",\"languageId\":\"shaderlab\",\"version\":1,\"text\":\"Shader\"}}}"
            })
            {
                await MessageFraming.WriteAsync(input, Encoding.UTF8.GetBytes(message), CancellationToken.None);
            }
            input.Position = 0;
            using CancellationTokenSource cancellation = new CancellationTokenSource();
            using DiagnosticBlockingOutput output = new DiagnosticBlockingOutput();
            JsonRpcConnection connection = new JsonRpcConnection(input, output, TextWriter.Null);
            _ = new LspServer(connection, TextWriter.Null);
            Task running = connection.RunAsync(cancellation.Token);
            await output.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            try { await running.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (OperationCanceledException) { }
            Assert.True(running.IsCompleted);
        }

        private sealed class DiagnosticBlockingOutput : MemoryStream
        {
            public TaskCompletionSource Entered { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (Encoding.UTF8.GetString(buffer.Span).Contains("publishDiagnostics", StringComparison.Ordinal))
                {
                    Entered.TrySetResult();
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                await base.WriteAsync(buffer, cancellationToken);
            }
        }

        private sealed class BlockingOutput : MemoryStream
        {
            public TaskCompletionSource Entered { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource Release { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                Entered.TrySetResult();
                await Release.Task.WaitAsync(cancellationToken);
                await base.WriteAsync(buffer, cancellationToken);
            }
        }
    }
}
