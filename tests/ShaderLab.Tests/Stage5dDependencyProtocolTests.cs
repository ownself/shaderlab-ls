using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.LanguageServer;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class Stage5dDependencyProtocolTests
    {
        [Fact]
        public async Task ForeignDependencyOverlaySuppressesBothRulesAndCloseRestoresUnchangedHost()
        {
            string root = Path.Combine(Path.GetTempPath(), "stage5d-dependency-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "shared.hlsl");
                File.WriteAllText(header, string.Empty);
                string host = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
                string dependency = new Uri(header).AbsoluteUri;
                const string line = "float use(S value){/*😀*/ return value.fielx+f(1,2);}";
                string text = MissingFieldDiagnosticsTests.Shader("#include \"shared.hlsl\"\nstruct S {float field;}; float f(int a);\n" + line);

                // Verify the empty real include permits the actual producer's host-only baseline.
                var documents = new DocumentStore();
                documents.Open(host, "shaderlab", text, 7);
                var analysis = new DocumentAnalysis(documents.Get(host)!);
                EntryDependencies.Capture(analysis, new WorkspaceFileProvider(documents), new IncludeConfiguration(root), CancellationToken.None);
                Assert.Equal(ShaderLab.Preprocessing.GuardedAnalysisStatus.Accepted, Assert.Single(analysis.RoutedEntries).Analysis.Status);
                Assert.Equal(new[] { "HlslArgumentCount", "HlslMissingField" },
                    DiagnosticsProvider.Build(analysis).Diagnostics.Select(d => d.Code).OrderBy(code => code, StringComparer.Ordinal));

                string Open(string uri, string language, string content, int version) => Notify("textDocument/didOpen",
                    "{\"textDocument\":{\"uri\":\"" + uri + "\",\"languageId\":\"" + language + "\",\"version\":" + version + ",\"text\":\"" + JsonEncodedText.Encode(content) + "\"}}");
                string Barrier(int id) => "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"textDocument/documentSymbol\",\"params\":{\"textDocument\":{\"uri\":\"" + host + "\"}}}";
                var (messages, server, log) = await Run(
                    "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"initializationOptions\":{\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(root) + "\"}}}}",
                    Notify("initialized", "{}"), Open(host, "shaderlab", text, 7), Barrier(2),
                    Open(dependency, "hlsl", "float external;", 1), Barrier(3),
                    Notify("textDocument/didChange", "{\"textDocument\":{\"uri\":\"" + dependency + "\",\"version\":2},\"contentChanges\":[{\"text\":\"int editedExternal;\"}]}"), Barrier(4),
                    Notify("textDocument/didClose", "{\"textDocument\":{\"uri\":\"" + dependency + "\"}}"), Barrier(5));

                int ResponseIndex(int id) => messages.FindIndex(m => m.TryGetProperty("id", out var value) && value.ValueKind == JsonValueKind.Number && value.GetInt32() == id);
                var reports = messages.Select((message, index) => (message, index)).Where(pair =>
                    pair.message.TryGetProperty("method", out var method) && method.GetString() == "textDocument/publishDiagnostics" &&
                    pair.message.GetProperty("params").GetProperty("uri").GetString() == host).ToArray();
                // Open(host), Open(dep) and Close(dep) publish synchronously; Change(dep) defers
                // host diagnostics behind queued requests and is coalesced by immediate Close(dep).
                Assert.Equal(3, reports.Length);
                Assert.InRange(reports[0].index, ResponseIndex(1) + 1, ResponseIndex(2) - 1);
                Assert.InRange(reports[1].index, ResponseIndex(2) + 1, ResponseIndex(3) - 1);
                Assert.InRange(reports[2].index, ResponseIndex(4) + 1, ResponseIndex(5) - 1);
                for (int i = 0; i < reports.Length; i++)
                {
                    var publication = reports[i].message.GetProperty("params");
                    Assert.Equal(7, publication.GetProperty("version").GetInt32());
                    var diagnostics = publication.GetProperty("diagnostics").EnumerateArray().ToArray();
                    if (i == 1) { Assert.Empty(diagnostics); continue; }
                    Assert.Equal(2, diagnostics.Length);
                    foreach (var (code, token) in new[] { ("HlslMissingField", "fielx"), ("HlslArgumentCount", "f") })
                    {
                        var diagnostic = Assert.Single(diagnostics, d => d.GetProperty("code").GetString() == code);
                        Assert.Equal(1, diagnostic.GetProperty("severity").GetInt32());
                        int start = line.IndexOf(token == "f" ? "f(1,2)" : token, StringComparison.Ordinal);
                        var range = diagnostic.GetProperty("range");
                        Assert.Equal(4, range.GetProperty("start").GetProperty("line").GetInt32());
                        Assert.Equal(4, range.GetProperty("end").GetProperty("line").GetInt32());
                        Assert.Equal(start, range.GetProperty("start").GetProperty("character").GetInt32());
                        Assert.Equal(start + token.Length, range.GetProperty("end").GetProperty("character").GetInt32());
                    }
                }
                Assert.Equal(text, server.Documents.Get(host)!.Snapshot.Text);
                Assert.Equal(7, server.Documents.Get(host)!.Snapshot.Version);
                Assert.Null(server.Documents.Get(dependency));
                Assert.Equal(string.Empty, File.ReadAllText(header));
                Assert.DoesNotContain(messages, m => m.TryGetProperty("error", out _));
                Assert.DoesNotContain("handler failed", log);
            }
            finally { Directory.Delete(root, true); }
        }

        private static string Notify(string method, string parameters) =>
            "{\"jsonrpc\":\"2.0\",\"method\":\"" + method + "\",\"params\":" + parameters + "}";

        private static async Task<(List<JsonElement> Messages, LspServer Server, string Log)> Run(params string[] messages)
        {
            using var input = new MemoryStream();
            foreach (string message in messages)
                await MessageFraming.WriteAsync(input, Encoding.UTF8.GetBytes(message), CancellationToken.None);
            input.Position = 0;
            using var output = new MemoryStream();
            using var log = new StringWriter();
            var connection = new JsonRpcConnection(input, output, log);
            var server = new LspServer(connection, log);
            await connection.RunAsync(CancellationToken.None);
            output.Position = 0;
            var responses = new List<JsonElement>();
            byte[]? body;
            while ((body = await MessageFraming.ReadAsync(output, CancellationToken.None)) != null)
            {
                using var response = JsonDocument.Parse(body);
                responses.Add(response.RootElement.Clone());
            }
            return (responses, server, log.ToString());
        }
    }
}
