using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    public sealed class M3InteractiveExperienceTests
    {
        [Fact]
        public async Task DidChangeOnSharedHeaderPrioritizesHoverBeforeDeferredDependentDiagnostics()
        {
            string root = Path.Combine(Path.GetTempPath(), "m3-defer-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var input = new Wire();
            using var output = new Wire();
            using var log = new StringWriter();
            var connection = new JsonRpcConnection(input, output, log);
            var server = new LspServer(connection, log);
            Task run = connection.RunAsync(timeout.Token);
            try
            {
                string headerPath = Path.Combine(root, "shared.hlsl");
                string shaderPath = Path.Combine(root, "main.shader");
                File.WriteAllText(headerPath, "float helper(float x) { return x; }\n");
                string headerUri = new Uri(headerPath).AbsoluteUri;
                string shaderUri = new Uri(shaderPath).AbsoluteUri;
                string shaderText = "Shader \"Test/Defer\" { SubShader { Pass { HLSLPROGRAM\n#include \"shared.hlsl\"\nfloat4 frag() : SV_Target { return helper(1.0); }\nENDHLSL } } }\n";

                await Send(input, Request(1, "initialize", new { initializationOptions = new { includes = new { projectRoot = root } } }), timeout.Token);
                Assert.Equal(1, (await Read(output, timeout.Token)).GetProperty("id").GetInt32());
                await Send(input, Notify("initialized", new { }), timeout.Token);

                await Send(input, Notify("textDocument/didOpen", new { textDocument = new { uri = shaderUri, languageId = "shaderlab", version = 1, text = shaderText } }), timeout.Token);
                JsonElement initialShaderDiag = await Read(output, timeout.Token);
                Assert.Equal("textDocument/publishDiagnostics", initialShaderDiag.GetProperty("method").GetString());
                Assert.Equal(shaderUri, initialShaderDiag.GetProperty("params").GetProperty("uri").GetString());

                await Send(input, Notify("textDocument/didOpen", new { textDocument = new { uri = headerUri, languageId = "hlsl", version = 1, text = "float helper(float x) { return x; }\n" } }), timeout.Token);
                await ReadDiagnosticsFor(output, new[] { headerUri, shaderUri }, timeout.Token);

                // Send didChange(header) and hover(header) back-to-back without waiting:
                // hover must be served before dependent main.shader diagnostics are republished.
                string updatedHeader = "float helper(float x) { return x + 1.0; }\n";
                await Send(input, Notify("textDocument/didChange", new
                {
                    textDocument = new { uri = headerUri, version = 2 },
                    contentChanges = new[] { new { text = updatedHeader } }
                }), timeout.Token);
                await Send(input, Request(2, "textDocument/hover", new
                {
                    textDocument = new { uri = headerUri },
                    position = new { line = 0, character = 8 }
                }), timeout.Token);

                var observed = new List<JsonElement>();
                int hoverIndex = -1;
                int dependentDiagIndex = -1;
                while (hoverIndex < 0 || dependentDiagIndex < 0)
                {
                    JsonElement msg = await Read(output, timeout.Token);
                    int idx = observed.Count;
                    observed.Add(msg);
                    if (msg.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.GetInt32() == 2)
                    {
                        hoverIndex = idx;
                        Assert.Equal("markdown", msg.GetProperty("result").GetProperty("contents").GetProperty("kind").GetString());
                        Assert.Contains("helper", msg.GetProperty("result").GetProperty("contents").GetProperty("value").GetString());
                    }
                    else if (msg.TryGetProperty("method", out var method) && method.GetString() == "textDocument/publishDiagnostics" &&
                        msg.GetProperty("params").GetProperty("uri").GetString() == shaderUri)
                    {
                        dependentDiagIndex = idx;
                    }
                }
                Assert.True(hoverIndex < dependentDiagIndex, $"Expected hover ({hoverIndex}) before deferred dependent diagnostics ({dependentDiagIndex}).");

                await Send(input, Request(3, "shutdown", null), timeout.Token);
                Assert.Equal(3, (await Read(output, timeout.Token)).GetProperty("id").GetInt32());
                await Send(input, Notify("exit", new { }), timeout.Token);
                await run.WaitAsync(timeout.Token);
                Assert.DoesNotContain("handler failed", log.ToString());
            }
            finally
            {
                timeout.Cancel();
                input.Complete();
                await IgnoreCancellation(run);
                if (Directory.Exists(root)) { Directory.Delete(root, true); }
            }
        }

        [Fact]
        public async Task RapidBurstOf100DidChangesDoesNotDisconnectAndCoalescesDependentDiagnostics()
        {
            string root = Path.Combine(Path.GetTempPath(), "m3-burst-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string headerPath = Path.Combine(root, "shared.hlsl");
                string shaderPath = Path.Combine(root, "main.shader");
                File.WriteAllText(headerPath, "float v = 0;\n");
                string headerUri = new Uri(headerPath).AbsoluteUri;
                string shaderUri = new Uri(shaderPath).AbsoluteUri;
                string shaderText = "Shader \"Test/Burst\" { SubShader { Pass { HLSLPROGRAM\n#include \"shared.hlsl\"\nfloat4 frag() : SV_Target { return v; }\nENDHLSL } } }\n";

                using var input = new MemoryStream();
                await WriteFrame(input, Request(1, "initialize", new { initializationOptions = new { includes = new { projectRoot = root } } }));
                await WriteFrame(input, Notify("initialized", new { }));
                await WriteFrame(input, Notify("textDocument/didOpen", new { textDocument = new { uri = shaderUri, languageId = "shaderlab", version = 1, text = shaderText } }));
                await WriteFrame(input, Notify("textDocument/didOpen", new { textDocument = new { uri = headerUri, languageId = "hlsl", version = 1, text = "float v = 0;\n" } }));
                for (int version = 2; version <= 101; version++)
                {
                    await WriteFrame(input, Notify("textDocument/didChange", new
                    {
                        textDocument = new { uri = headerUri, version },
                        contentChanges = new[] { new { text = $"float v = {version};\n" } }
                    }));
                }
                await WriteFrame(input, Request(2, "textDocument/hover", new
                {
                    textDocument = new { uri = headerUri },
                    position = new { line = 0, character = 6 }
                }));
                input.Position = 0;

                using var output = new MemoryStream();
                using var log = new StringWriter();
                var connection = new JsonRpcConnection(input, output, log);
                var server = new LspServer(connection, log);
                await connection.RunAsync(CancellationToken.None);

                Assert.Equal(101, server.Documents.Get(headerUri)!.Snapshot.Version);
                output.Position = 0;
                var messages = new List<JsonElement>();
                byte[]? body;
                while ((body = await MessageFraming.ReadAsync(output, CancellationToken.None)) != null)
                {
                    using var doc = JsonDocument.Parse(body);
                    messages.Add(doc.RootElement.Clone());
                }
                Assert.DoesNotContain(messages, m => m.TryGetProperty("error", out _));
                var hover = Assert.Single(messages, m => m.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.GetInt32() == 2);
                Assert.Contains("v", hover.GetProperty("result").GetProperty("contents").GetProperty("value").GetString());
                int shaderPublishes = messages.Count(m =>
                    m.TryGetProperty("method", out var method) && method.GetString() == "textDocument/publishDiagnostics" &&
                    m.GetProperty("params").GetProperty("uri").GetString() == shaderUri);
                // 1 from didOpen(shader) + 1 from didOpen(header) + at most a few coalesced deferred publishes (nowhere near 100).
                Assert.InRange(shaderPublishes, 3, 10);
                Assert.DoesNotContain("handler failed", log.ToString());
            }
            finally
            {
                if (Directory.Exists(root)) { Directory.Delete(root, true); }
            }
        }

        [Fact]
        public async Task LargeCompletionScopeReturnsCompletionListWithIsIncompleteTrue()
        {
            string root = Path.Combine(Path.GetTempPath(), "m3-comp-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string filePath = Path.Combine(root, "many.hlsl");
                var sb = new StringBuilder();
                for (int i = 0; i < 600; i++)
                {
                    sb.Append("float sym_").Append(i.ToString("D3")).Append(";\n");
                }
                int broadLine = 600;
                sb.Append("float useBroad() { return sym_; }\n");
                int narrowLine = 601;
                sb.Append("float useNarrow() { return sym_59; }\n");
                string text = sb.ToString();
                File.WriteAllText(filePath, text);
                string uri = new Uri(filePath).AbsoluteUri;

                using var input = new MemoryStream();
                await WriteFrame(input, Request(1, "initialize", new { initializationOptions = new { includes = new { projectRoot = root } } }));
                await WriteFrame(input, Notify("initialized", new { }));
                await WriteFrame(input, Notify("textDocument/didOpen", new { textDocument = new { uri, languageId = "hlsl", version = 1, text } }));
                await WriteFrame(input, Request(2, "textDocument/completion", new
                {
                    textDocument = new { uri },
                    position = new { line = broadLine, character = "float useBroad() { return sym_".Length }
                }));
                await WriteFrame(input, Request(3, "textDocument/completion", new
                {
                    textDocument = new { uri },
                    position = new { line = narrowLine, character = "float useNarrow() { return sym_59".Length }
                }));
                await WriteFrame(input, Request(4, "shutdown", null));
                await WriteFrame(input, Notify("exit", new { }));
                input.Position = 0;

                using var output = new MemoryStream();
                using var log = new StringWriter();
                var connection = new JsonRpcConnection(input, output, log);
                _ = new LspServer(connection, log);
                await connection.RunAsync(CancellationToken.None);

                output.Position = 0;
                var messages = new List<JsonElement>();
                byte[]? body;
                while ((body = await MessageFraming.ReadAsync(output, CancellationToken.None)) != null)
                {
                    using var doc = JsonDocument.Parse(body);
                    messages.Add(doc.RootElement.Clone());
                }

                JsonElement broadResult = messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 2).GetProperty("result");
                Assert.Equal(JsonValueKind.Object, broadResult.ValueKind);
                Assert.True(broadResult.GetProperty("isIncomplete").GetBoolean());
                Assert.Equal(512, broadResult.GetProperty("items").GetArrayLength());

                JsonElement narrowResult = messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 3).GetProperty("result");
                Assert.Equal(JsonValueKind.Array, narrowResult.ValueKind);
                Assert.Equal(10, narrowResult.GetArrayLength());
                Assert.DoesNotContain("budget exceeded", log.ToString(), StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                if (Directory.Exists(root)) { Directory.Delete(root, true); }
            }
        }

        [Fact]
        public async Task ExploratoryStructHoverReturnsMarkdownWithHlslCodeFence()
        {
            string root = Path.Combine(Path.GetTempPath(), "m3-hover-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string defsPath = Path.Combine(root, "defs.hlsl");
                string usePath = Path.Combine(root, "use.hlsl");
                File.WriteAllText(defsPath, "struct InputData { float3 positionWS; half3 normalWS; };\n");
                string useText = "#include \"missing_dep.hlsl\"\n#include \"defs.hlsl\"\nfloat shade(InputData data) { return 0; }\n";
                File.WriteAllText(usePath, useText);
                string useUri = new Uri(usePath).AbsoluteUri;

                using var input = new MemoryStream();
                await WriteFrame(input, Request(1, "initialize", new { initializationOptions = new { includes = new { projectRoot = root } } }));
                await WriteFrame(input, Notify("initialized", new { }));
                await WriteFrame(input, Notify("textDocument/didOpen", new { textDocument = new { uri = useUri, languageId = "hlsl", version = 1, text = useText } }));
                await WriteFrame(input, Request(2, "textDocument/hover", new
                {
                    textDocument = new { uri = useUri },
                    position = new { line = 2, character = "float shade(".Length + 2 }
                }));
                await WriteFrame(input, Request(3, "shutdown", null));
                await WriteFrame(input, Notify("exit", new { }));
                input.Position = 0;

                using var output = new MemoryStream();
                using var log = new StringWriter();
                var connection = new JsonRpcConnection(input, output, log);
                _ = new LspServer(connection, log);
                await connection.RunAsync(CancellationToken.None);

                output.Position = 0;
                var messages = new List<JsonElement>();
                byte[]? body;
                while ((body = await MessageFraming.ReadAsync(output, CancellationToken.None)) != null)
                {
                    using var doc = JsonDocument.Parse(body);
                    messages.Add(doc.RootElement.Clone());
                }

                JsonElement hover = messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 2).GetProperty("result");
                Assert.Equal(JsonValueKind.Object, hover.ValueKind);
                Assert.Equal("markdown", hover.GetProperty("contents").GetProperty("kind").GetString());
                string value = hover.GetProperty("contents").GetProperty("value").GetString()!;
                Assert.Contains("```hlsl", value);
                Assert.Contains("InputData", value);
            }
            finally
            {
                if (Directory.Exists(root)) { Directory.Delete(root, true); }
            }
        }

        private static string Request(int id, string method, object? parameters) =>
            JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters });

        private static string Notify(string method, object parameters) =>
            JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters });

        private static Task WriteFrame(Stream stream, string payload) =>
            MessageFraming.WriteAsync(stream, Encoding.UTF8.GetBytes(payload), CancellationToken.None);

        private static Task Send(Stream stream, string payload, CancellationToken token) =>
            MessageFraming.WriteAsync(stream, Encoding.UTF8.GetBytes(payload), token);

        private static async Task<JsonElement> Read(Stream stream, CancellationToken token)
        {
            byte[]? body = await MessageFraming.ReadAsync(stream, token);
            Assert.NotNull(body);
            using var doc = JsonDocument.Parse(body!);
            return doc.RootElement.Clone();
        }

        private static async Task ReadDiagnosticsFor(Stream stream, IEnumerable<string> uris, CancellationToken token)
        {
            var remaining = new HashSet<string>(uris, StringComparer.Ordinal);
            while (remaining.Count > 0)
            {
                JsonElement msg = await Read(stream, token);
                if (msg.TryGetProperty("method", out var method) && method.GetString() == "textDocument/publishDiagnostics")
                {
                    remaining.Remove(msg.GetProperty("params").GetProperty("uri").GetString()!);
                }
            }
        }

        private static async Task IgnoreCancellation(Task task)
        {
            try { await task; }
            catch (OperationCanceledException) { }
        }

        private sealed class Wire : Stream
        {
            private readonly Channel<byte[]> chunks = Channel.CreateUnbounded<byte[]>();
            private byte[] current = Array.Empty<byte>();
            private int offset;
            public void Complete() { chunks.Writer.TryComplete(); }
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
            public override int Read(byte[] buffer, int index, int count) => ReadAsync(buffer.AsMemory(index, count)).AsTask().GetAwaiter().GetResult();
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                while (offset == current.Length)
                {
                    if (!await chunks.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false)) { return 0; }
                    if (chunks.Reader.TryRead(out byte[]? next)) { current = next; offset = 0; }
                }
                int copy = Math.Min(buffer.Length, current.Length - offset);
                current.AsMemory(offset, copy).CopyTo(buffer);
                offset += copy;
                return copy;
            }
            public override void Write(byte[] buffer, int index, int count)
            {
                byte[] copy = new byte[count];
                Buffer.BlockCopy(buffer, index, copy, 0, count);
                chunks.Writer.TryWrite(copy);
            }
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                chunks.Writer.TryWrite(buffer.ToArray());
                return ValueTask.CompletedTask;
            }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }
    }
}
