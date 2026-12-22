using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.LanguageServer.Protocol;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class ProtocolTests
    {
        private static readonly CancellationToken None = CancellationToken.None;

        [Fact]
        public async Task FramingHandlesFragmentationUnicodeAndConsecutiveMessages()
        {
            using MemoryStream wire = new MemoryStream();
            byte[] first = Encoding.UTF8.GetBytes("中文😀");
            await MessageFraming.WriteAsync(wire, first, None);
            await MessageFraming.WriteAsync(wire, Array.Empty<byte>(), None);
            Assert.StartsWith("Content-Length: 10\r\n\r\n", Encoding.UTF8.GetString(wire.ToArray()));
            using FragmentedStream input = new FragmentedStream(wire.ToArray());
            Assert.Equal(first, await MessageFraming.ReadAsync(input, None));
            Assert.Empty((await MessageFraming.ReadAsync(input, None))!);
            Assert.Null(await MessageFraming.ReadAsync(input, None));
        }

        [Theory]
        [InlineData("Content-Length: -1\r\n\r\n")]
        [InlineData("Content-Length: 16777217\r\n\r\n")]
        [InlineData("Content-Length: 999999999999\r\n\r\n")]
        [InlineData("Content-Length: 0\r\nContent-Length: 0\r\n\r\n")]
        [InlineData("Other: 1\r\n\r\n")]
        [InlineData("bad\r\n\r\n")]
        [InlineData("Content-Length: 1\r\n\r\n")]
        [InlineData("Content-Length: 0\r\n")]
        public async Task InvalidOrTruncatedFramesAreRejected(string wire)
        {
            using MemoryStream input = new MemoryStream(Encoding.ASCII.GetBytes(wire));
            await Assert.ThrowsAsync<InvalidDataException>(() => MessageFraming.ReadAsync(input, None));
        }

        [Fact]
        public async Task HeaderLimitAndCancellationAreEnforced()
        {
            using MemoryStream input = new MemoryStream(Encoding.ASCII.GetBytes(new string('a', MessageFraming.MaximumHeaderBytes + 1)));
            await Assert.ThrowsAsync<InvalidDataException>(() => MessageFraming.ReadAsync(input, None));
            using CancellationTokenSource cancel = new CancellationTokenSource();
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MessageFraming.ReadAsync(input, cancel.Token));
        }

        [Fact]
        public async Task ExtraHeadersAndCaseInsensitiveLengthAreAccepted()
        {
            using MemoryStream input = new MemoryStream(Encoding.ASCII.GetBytes("content-length: 2\r\nContent-Type: application/vscode-jsonrpc; charset=utf-8\r\n\r\n{}"));
            Assert.Equal(Encoding.UTF8.GetBytes("{}"), await MessageFraming.ReadAsync(input, None));
        }

        [Theory]
        [InlineData("{", -32700)]
        [InlineData("[]", -32600)]
        [InlineData("{}", -32600)]
        [InlineData("{\"jsonrpc\":\"1.0\",\"id\":1,\"method\":\"x\"}", -32600)]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":{},\"method\":\"x\"}", -32600)]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":3}", -32600)]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"x\"}", -32601)]
        [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"x\",\"params\":null}", -32602)]
        public async Task ProtocolErrorsHaveStandardCodesAndDoNotBreakNextMessage(string message, int expected)
        {
            using MemoryStream input = new MemoryStream();
            await WriteJson(input, message);
            await WriteJson(input, "{\"jsonrpc\":\"2.0\",\"id\":\"next\",\"method\":\"x\"}");
            input.Position = 0;
            using MemoryStream output = new MemoryStream();
            await new JsonRpcConnection(input, output, TextWriter.Null).RunAsync(None);
            output.Position = 0;
            using JsonDocument first = await ReadJson(output);
            Assert.Equal(expected, first.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            using JsonDocument next = await ReadJson(output);
            Assert.Equal("next", next.RootElement.GetProperty("id").GetString());
            Assert.Null(await MessageFraming.ReadAsync(output, None));
        }

        [Fact]
        public async Task ExplicitDispatchPreservesIdsAndSuppressesNotificationResponses()
        {
            using MemoryStream input = new MemoryStream();
            string[] messages = {
                "{\"jsonrpc\":\"2.0\",\"method\":\"unknown\"}",
                "{\"jsonrpc\":\"2.0\",\"method\":\"echo\",\"params\":{}}",
                "{\"jsonrpc\":\"2.0\",\"id\":\"中文😀\",\"method\":\"echo\",\"params\":{\"text\":\"你好\"}}",
                "{\"jsonrpc\":\"2.0\",\"id\":9007199254740993,\"method\":\"echo\"}",
                "{\"jsonrpc\":\"2.0\",\"id\":null,\"method\":\"echo\"}",
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":null}",
                "{\"jsonrpc\":\"2.0\",\"id\":2,\"error\":{\"code\":-1,\"message\":\"x\"}}"
            };
            foreach (string message in messages) { await WriteJson(input, message); }
            input.Position = 0;
            using MemoryStream output = new MemoryStream();
            JsonRpcConnection connection = new JsonRpcConnection(input, output, TextWriter.Null);
            int calls = 0;
            connection.Register("echo", (parameters, token) => { calls++; return Task.FromResult(parameters); });
            await connection.RunAsync(None);
            Assert.Equal(4, calls);
            output.Position = 0;
            using JsonDocument first = await ReadJson(output);
            Assert.Equal("中文😀", first.RootElement.GetProperty("id").GetString());
            Assert.Equal("你好", first.RootElement.GetProperty("result").GetProperty("text").GetString());
            using JsonDocument second = await ReadJson(output);
            Assert.Equal("9007199254740993", second.RootElement.GetProperty("id").GetRawText());
            Assert.Equal(JsonValueKind.Null, second.RootElement.GetProperty("result").ValueKind);
            using JsonDocument third = await ReadJson(output);
            Assert.Equal(JsonValueKind.Null, third.RootElement.GetProperty("id").ValueKind);
            Assert.Null(await MessageFraming.ReadAsync(output, None));
        }

        [Fact]
        public async Task HandlerFailuresAreContained()
        {
            using MemoryStream input = new MemoryStream();
            await WriteJson(input, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"invalid\"}");
            await WriteJson(input, "{\"jsonrpc\":\"2.0\",\"method\":\"broken\"}");
            await WriteJson(input, "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"broken\"}");
            input.Position = 0;
            using MemoryStream output = new MemoryStream();
            JsonRpcConnection connection = new JsonRpcConnection(input, output, TextWriter.Null);
            connection.Register("invalid", (p, c) => throw new RpcInvalidParamsException());
            connection.Register("broken", (p, c) => throw new InvalidOperationException("private details"));
            await connection.RunAsync(None);
            output.Position = 0;
            using JsonDocument first = await ReadJson(output);
            Assert.Equal(-32602, first.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            using JsonDocument second = await ReadJson(output);
            Assert.Equal(-32603, second.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            Assert.DoesNotContain("private details", second.RootElement.GetRawText());
            Assert.Null(await MessageFraming.ReadAsync(output, None));
        }

        [Fact]
        public async Task ConcurrentNotificationsAreWrittenAsCompleteFrames()
        {
            using MemoryStream input = new MemoryStream();
            using MemoryStream output = new MemoryStream();
            using JsonDocument parameters = JsonDocument.Parse("{\"text\":\"中文😀\"}");
            JsonRpcConnection connection = new JsonRpcConnection(input, output, TextWriter.Null);
            Task[] writes = new Task[50];
            for (int index = 0; index < writes.Length; index++)
            {
                writes[index] = Task.Run(() => connection.NotifyAsync("test/notice", parameters.RootElement, None));
            }

            await Task.WhenAll(writes);
            output.Position = 0;
            for (int index = 0; index < writes.Length; index++)
            {
                using JsonDocument message = await ReadJson(output);
                Assert.Equal("test/notice", message.RootElement.GetProperty("method").GetString());
                Assert.Equal("中文😀", message.RootElement.GetProperty("params").GetProperty("text").GetString());
                Assert.False(message.RootElement.TryGetProperty("id", out _));
            }

            Assert.Null(await MessageFraming.ReadAsync(output, None));
        }

        [Fact]
        public async Task StandaloneProcessUsesOnlyFramedStdoutAndContinuesAfterParseError()
        {
            // Project reference builds the server; use its own runtime configuration for execution.
            string assembly = typeof(JsonRpcConnection).Assembly.Location;
            ProcessStartInfo start = new ProcessStartInfo("dotnet")
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                UseShellExecute = false
            };
            start.ArgumentList.Add("exec");
            start.ArgumentList.Add("--runtimeconfig");
            start.ArgumentList.Add(Path.ChangeExtension(typeof(ProtocolTests).Assembly.Location, ".runtimeconfig.json"));
            start.ArgumentList.Add(assembly);
            using Process process = Process.Start(start)!;
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            Task<string> errors = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await WriteJson(process.StandardInput.BaseStream, "{");
                await WriteJson(process.StandardInput.BaseStream, "{\"jsonrpc\":\"2.0\",\"method\":\"notice\"}");
                await WriteJson(process.StandardInput.BaseStream, "{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"unknown\"}");
                process.StandardInput.Close();
                using JsonDocument first = JsonDocument.Parse((await MessageFraming.ReadAsync(process.StandardOutput.BaseStream, timeout.Token))!);
                Assert.Equal(-32700, first.RootElement.GetProperty("error").GetProperty("code").GetInt32());
                using JsonDocument second = JsonDocument.Parse((await MessageFraming.ReadAsync(process.StandardOutput.BaseStream, timeout.Token))!);
                Assert.Equal(7, second.RootElement.GetProperty("id").GetInt32());
                Assert.Null(await MessageFraming.ReadAsync(process.StandardOutput.BaseStream, timeout.Token));
                await process.WaitForExitAsync(timeout.Token);
                // EOF without shutdown/exit is an abnormal LSP session termination.
                Assert.Equal(1, process.ExitCode);
                Assert.Equal("", await errors);
            }
            finally
            {
                if (!process.HasExited) { process.Kill(true); }
            }
        }

        [Fact]
        public async Task StandaloneProcessRejectsMalformedFramesWithoutStdoutPollution()
        {
            ProcessStartInfo start = new ProcessStartInfo("dotnet")
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                UseShellExecute = false
            };
            start.ArgumentList.Add("exec");
            start.ArgumentList.Add("--runtimeconfig");
            start.ArgumentList.Add(Path.ChangeExtension(typeof(ProtocolTests).Assembly.Location, ".runtimeconfig.json"));
            start.ArgumentList.Add(typeof(JsonRpcConnection).Assembly.Location);
            using Process process = Process.Start(start)!;
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            Task<string> output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            Task<string> errors = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.StandardInput.WriteAsync("Content-Length: -1\r\n\r\n");
                process.StandardInput.Close();
                await process.WaitForExitAsync(timeout.Token);
                Assert.Equal(1, process.ExitCode);
                Assert.Equal("", await output);
                Assert.Contains("transport failed", await errors);
            }
            finally
            {
                if (!process.HasExited) { process.Kill(true); }
            }
        }

        private static Task WriteJson(Stream stream, string json)
        {
            return MessageFraming.WriteAsync(stream, Encoding.UTF8.GetBytes(json), None);
        }

        private static async Task<JsonDocument> ReadJson(Stream stream)
        {
            return JsonDocument.Parse((await MessageFraming.ReadAsync(stream, None))!);
        }

        private sealed class FragmentedStream : MemoryStream
        {
            public FragmentedStream(byte[] bytes) : base(bytes) { }
            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                return base.ReadAsync(buffer.Slice(0, Math.Min(buffer.Length, 1)), cancellationToken);
            }
        }
    }
}
