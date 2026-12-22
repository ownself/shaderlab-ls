using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.LanguageServer.Protocol;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class ReferenceResponseGuardTests
    {
        [Fact]
        public async Task LateFileChangeReturnsContentModifiedAndValidatorDoesNotLeak()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var input = new OrderedDispatchProtocolTests.Wire(); using var output = new GateOutput();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null);
            string path = Path.GetTempFileName(); File.WriteAllText(path, "before");
            var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            connection.Register("references", (_, _) =>
            {
                connection.ValidateResponseAtCommit(() => File.ReadAllText(path) == "before"); prepared.SetResult();
                using var json = JsonDocument.Parse("[]"); return Task.FromResult(json.RootElement.Clone());
            });
            connection.Register("validatorThrows", (_, _) =>
            { connection.ValidateResponseAtCommit(() => throw new IOException("check failed")); return Task.FromResult(default(JsonElement)); });
            var cancelPrepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            connection.Register("cancel", async (_, token) =>
            {
                connection.ValidateResponseAtCommit(() => false); cancelPrepared.SetResult();
                await Task.Delay(Timeout.Infinite, token); return default;
            });
            connection.Register("failed", (_, _) =>
            { connection.ValidateResponseAtCommit(() => false); throw new RpcInvalidParamsException(); });
            connection.Register("next", (_, _) => Task.FromResult(default(JsonElement)));
            async Task Send(int id, string method) => await MessageFraming.WriteAsync(input,
                Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"" + method + "\",\"params\":{}}"), timeout.Token);
            async Task<JsonElement> Read()
            { using var json = JsonDocument.Parse((await MessageFraming.ReadAsync(output.Wire, timeout.Token))!); return json.RootElement.Clone(); }
            Task run = connection.RunAsync(timeout.Token);
            using var notification = JsonDocument.Parse("{}");
            Task occupying = connection.NotifyAsync("test", notification.RootElement, timeout.Token);
            try
            {
                await output.Entered.Task.WaitAsync(timeout.Token); await Send(1, "references"); await prepared.Task.WaitAsync(timeout.Token);
                File.WriteAllText(path, "after"); output.Release.SetResult(); await occupying;
                await Read();
                Assert.Equal(-32801, (await Read()).GetProperty("error").GetProperty("code").GetInt32());
                await Send(2, "failed"); Assert.Equal(-32602, (await Read()).GetProperty("error").GetProperty("code").GetInt32());
                await Send(3, "next"); Assert.True((await Read()).TryGetProperty("result", out _));
                await Send(4, "validatorThrows"); Assert.Equal(-32801, (await Read()).GetProperty("error").GetProperty("code").GetInt32());
                await Send(5, "next"); Assert.True((await Read()).TryGetProperty("result", out _));
                await Send(6, "cancel"); await cancelPrepared.Task.WaitAsync(timeout.Token);
                await MessageFraming.WriteAsync(input, Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"method\":\"$/cancelRequest\",\"params\":{\"id\":6}}"), timeout.Token);
                Assert.Equal(-32800, (await Read()).GetProperty("error").GetProperty("code").GetInt32());
                await Send(7, "next"); Assert.True((await Read()).TryGetProperty("result", out _));
            }
            finally
            {
                input.Complete(); output.Release.TrySetResult(); await run.WaitAsync(timeout.Token); File.Delete(path);
            }
        }
        private sealed class GateOutput : Stream
        {
            internal OrderedDispatchProtocolTests.Wire Wire { get; } = new();
            internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            private bool first = true;
            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            { if (first) { first = false; Entered.SetResult(); await Release.Task.WaitAsync(cancellationToken); } await Wire.WriteAsync(buffer, cancellationToken); }
            public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
            public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { } public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException(); public override void SetLength(long value) => throw new NotSupportedException();
        }
    }
}
