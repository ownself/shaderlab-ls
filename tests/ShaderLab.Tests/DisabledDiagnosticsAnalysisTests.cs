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
    public sealed class DisabledDiagnosticsAnalysisTests
    {
        [Fact]
        public async Task DisabledPublicationDoesNotReanalyzeCapturedDependencyConsumers()
        {
            string root = Path.Combine(Path.GetTempPath(), "disabled-dependency-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "shared.hlsl"); File.WriteAllText(header, "float target;");
                string uri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri;
                using var input = new MemoryStream(); using var output = new MemoryStream(); using var log = new StringWriter();
                var connection = new JsonRpcConnection(input, output, log); var server = new LspServer(connection, log);
                int parsed = 0; server.HlslParsed = _ => parsed++;
                using var enabled = JsonDocument.Parse(JsonSerializer.Serialize(new { includes = new { projectRoot = root }, diagnostics = true }));
                server.ApplyConfiguration(enabled.RootElement);
                server.Documents.Open(uri, "hlsl", "#include \"shared.hlsl\"\nfloat use(){return target;}", 1);
                await server.Publish(uri, CancellationToken.None); Assert.Equal(1, parsed);
                using var disabled = JsonDocument.Parse("{\"diagnostics\":false}"); server.ApplyConfiguration(disabled.RootElement);
                // Clearing diagnostics and republishing a captured consumer after dependency mutation stay lazy.
                await server.Publish(uri, CancellationToken.None);
                server.Documents.Open(new Uri(header).AbsoluteUri, "hlsl", "int target;", 2);
                await server.Publish(uri, CancellationToken.None);
                Assert.Equal(1, parsed);
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public async Task SynchronizationStaysLazyUntilFeatureOrDiagnosticsEnable()
        {
            using var input = new MemoryStream(); using var output = new MemoryStream(); using var log = new StringWriter();
            async Task Send(string method, object? parameters, int? id = null)
            {
                object message = id.HasValue ? new { jsonrpc = "2.0", method, @params = parameters, id = id.Value } : (object)new { jsonrpc = "2.0", method, @params = parameters };
                await MessageFraming.WriteAsync(input, JsonSerializer.SerializeToUtf8Bytes(message), CancellationToken.None);
            }
            string UriFor(int i) => new Uri(Path.Combine(Path.GetTempPath(), "disabled-diagnostics-public-" + i + ".hlsl")).AbsoluteUri;
            string text = "float target;\n" + string.Concat(Enumerable.Repeat("float helper(){return 1;}\n", 1000));
            await Send("initialize", new { initializationOptions = new { diagnostics = false } }, 1);
            await Send("initialized", new { });
            for (int i = 0; i < 20; i++) await Send("textDocument/didOpen", new { textDocument = new { uri = UriFor(i), languageId = "hlsl", version = 1, text } });
            await Send("textDocument/didChange", new { textDocument = new { uri = UriFor(0), version = 2 }, contentChanges = new[] { new { text } } });
            await Send("textDocument/didClose", new { textDocument = new { uri = UriFor(19) } });
            await Send("textDocument/hover", new { textDocument = new { uri = UriFor(0) }, position = new { line = 0, character = 7 } }, 2);
            await Send("workspace/didChangeConfiguration", new { settings = new { diagnostics = true } });
            await Send("workspace/didChangeConfiguration", new { settings = new { diagnostics = false } });
            await Send("shutdown", null, 3); await Send("exit", new { }); input.Position = 0;
            var connection = new JsonRpcConnection(input, output, log);
            var server = new LspServer(connection, log);
            int parsed = 0, bound = 0, hovers = 0;
            server.HlslParsed = _ => parsed++; server.HlslBound = () => bound++;
            connection.BeforeDispatch = (method, _) =>
            {
                if (method == "textDocument/hover") { Assert.Equal(0, parsed); Assert.Equal(0, bound); hovers++; }
                if (method == "workspace/didChangeConfiguration" && parsed == 0) { Assert.Fail("Hover must lazily analyze its own snapshot."); }
            };
            await connection.RunAsync(CancellationToken.None);
            Assert.Equal(1, hovers); Assert.Equal(19, parsed); Assert.Equal(parsed, bound);
            output.Position = 0; var messages = new List<JsonElement>(); byte[]? body;
            while ((body = await MessageFraming.ReadAsync(output, CancellationToken.None)) != null)
            { using var json = JsonDocument.Parse(body); messages.Add(json.RootElement.Clone()); }
            Assert.DoesNotContain(messages, m => m.TryGetProperty("error", out _));
            var publications = messages.Where(m => m.TryGetProperty("method", out var method) && method.GetString() == "textDocument/publishDiagnostics").Select(m => m.GetProperty("params")).ToArray();
            Assert.All(publications.Take(22), p => Assert.Empty(p.GetProperty("diagnostics").EnumerateArray()));
            Assert.Contains(publications, p => p.GetProperty("uri").GetString() == UriFor(0) && p.GetProperty("version").GetInt32() == 2);
            Assert.All(publications.TakeLast(19), p => Assert.Empty(p.GetProperty("diagnostics").EnumerateArray()));
        }
    }
}
