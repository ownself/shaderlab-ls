using System;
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
    public sealed class CurrentReferencesProtocolTests
    {
        [Fact]
        public async Task ManyOpenDocumentsKeepExactHelperSetsBeforeAndAfterDiscovery()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var input = new OrderedDispatchProtocolTests.Wire(); using var output = new OrderedDispatchProtocolTests.Wire();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null);
            var server = new LspServer(connection, TextWriter.Null) { IndexBuildPaused = true };
            string root = Path.Combine(Path.GetTempPath(), "synthetic-cold-postings-" + Guid.NewGuid()); Directory.CreateDirectory(root);
            string text = "float helper(){return 1;} float use(){float x=0;" + string.Concat(System.Linq.Enumerable.Repeat("x=x+1;", 300)) + "return helper();}";
            string[] uris = System.Linq.Enumerable.Range(0, 25).Select(i => new Uri(Path.Combine(root, "main" + i + ".hlsl")).AbsoluteUri).ToArray();
            int definition = text.IndexOf("helper", StringComparison.Ordinal), call = text.LastIndexOf("helper", StringComparison.Ordinal), id = 0;
            async Task Send(string method, object? parameters, int? request = null)
            {
                string json = request.HasValue ? JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters, id = request.Value }) : JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters });
                await MessageFraming.WriteAsync(input, Encoding.UTF8.GetBytes(json), timeout.Token);
            }
            async Task<JsonElement> Request(string method, object? parameters)
            {
                int request = ++id; await Send(method, parameters, request);
                while (true)
                {
                    using var document = JsonDocument.Parse((await MessageFraming.ReadAsync(output, timeout.Token))!);
                    if (document.RootElement.TryGetProperty("id", out var found) && found.GetInt32() == request) { return document.RootElement.Clone(); }
                }
            }
            async Task Exact(bool cold)
            {
                foreach (string uri in new[] { uris[0], uris[24], uris[0] })
                foreach (int anchor in new[] { definition, call })
                foreach (bool includeDeclaration in new[] { false, true })
                {
                    var query = new { textDocument = new { uri }, position = new { line = 0, character = anchor }, context = new { includeDeclaration } };
                    var response = await Request("textDocument/references", query);
                    Assert.False(response.TryGetProperty("error", out _), response.ToString());
                    var actual = response.GetProperty("result").EnumerateArray().ToArray();
                    int[] expected = includeDeclaration ? new[] { definition, call } : new[] { call };
                    Assert.Equal(expected, actual.Select(l => l.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32()));
                    Assert.All(actual, l =>
                    {
                        Assert.Equal(uri, l.GetProperty("uri").GetString());
                        var range = l.GetProperty("range");
                        Assert.Equal(0, range.GetProperty("start").GetProperty("line").GetInt32());
                        Assert.Equal(0, range.GetProperty("end").GetProperty("line").GetInt32());
                        Assert.Equal(6, range.GetProperty("end").GetProperty("character").GetInt32() - range.GetProperty("start").GetProperty("character").GetInt32());
                    });
                    var status = (await Request("workspace/executeCommand", new { command = "shaderlab.referenceStatus", arguments = new[] { query } })).GetProperty("result");
                    Assert.Equal("Partial", status.GetProperty("state").GetString());
                    Assert.Equal(cold ? "currentDocument" : "workspaceIndex", status.GetProperty("resultProvider").GetString());
                    Assert.DoesNotContain(status.GetProperty("rejectionDetails").EnumerateArray(), d => d.GetProperty("reason").GetString()!.Contains("Binding proof cap"));
                }
            }
            Task run = connection.RunAsync(timeout.Token);
            try
            {
                await Request("initialize", new { initializationOptions = new { workspaceIndex = new { roots = new[] { root }, strategy = "onDemand", performanceTest = true } } });
                await Send("initialized", new { });
                foreach (string uri in uris) { await Send("textDocument/didOpen", new { textDocument = new { uri, languageId = "hlsl", version = 1, text } }); }
                await Exact(true); Assert.False(server.IndexCompleted);
                server.IndexBuildPaused = false;
                for (int attempt = 0; attempt < 500 && !server.IndexCompleted; attempt++) { await Task.Delay(10, timeout.Token); }
                Assert.True(server.IndexCompleted); await Exact(false);
                await Request("shutdown", null); await Send("exit", new { }); await run.WaitAsync(timeout.Token);
            }
            finally { timeout.Cancel(); input.Complete(); try { await run; } catch (OperationCanceledException) { } Directory.Delete(root, true); }
        }
        [Theory]
        [InlineData(null)]
        [InlineData("legacy")]
        [InlineData("onDemand")]
        public async Task LocalExactRangesEditReopenAndCommitGuardWhileIndexUnfinished(string? strategy)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var input = new OrderedDispatchProtocolTests.Wire(); using var output = new OrderedDispatchProtocolTests.Wire();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null); var server = new LspServer(connection, TextWriter.Null);
            server.IndexBuildPaused = true;
            string root = Path.Combine(Path.GetTempPath(), "synthetic-local-" + Guid.NewGuid());
            Directory.CreateDirectory(root);
            string uri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri;
            const string text = "// 😀\nfloat f(float x){return x;}";
            int id = 0;
            int progressCount = 0;
            async Task Send(string method, object? parameters, int? request = null)
            {
                string json = request.HasValue ? JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters, id = request.Value }) :
                    JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters });
                await MessageFraming.WriteAsync(input, Encoding.UTF8.GetBytes(json), timeout.Token);
            }
            async Task<JsonElement> Request(string method, object? parameters)
            {
                int request = ++id; await Send(method, parameters, request);
                while (true)
                {
                    using var document = JsonDocument.Parse((await MessageFraming.ReadAsync(output, timeout.Token))!);
                    if (document.RootElement.TryGetProperty("method", out var notification) && notification.GetString() == "shaderlab/indexProgress") { progressCount++; }
                    if (document.RootElement.TryGetProperty("id", out var found) && found.GetInt32() == request)
                    { return document.RootElement.Clone(); }
                }
            }
            object Query() => new { textDocument = new { uri }, position = new { line = 1, character = 14 }, context = new { includeDeclaration = true } };
            async Task Open(int version) => await Send("textDocument/didOpen", new { textDocument = new { uri, languageId = "hlsl", version, text } });
            async Task Exact()
            {
                var response = await Request("textDocument/references", Query());
                Assert.False(response.TryGetProperty("error", out _), response.ToString());
                var result = response.GetProperty("result"); Assert.Equal(2, result.GetArrayLength());
                int[] columns = { 14, 24 }; int i = 0;
                foreach (var location in result.EnumerateArray())
                {
                    Assert.Equal(uri, location.GetProperty("uri").GetString());
                    var range = location.GetProperty("range");
                    Assert.Equal(1, range.GetProperty("start").GetProperty("line").GetInt32());
                    Assert.Equal(columns[i], range.GetProperty("start").GetProperty("character").GetInt32());
                    Assert.Equal(1, range.GetProperty("end").GetProperty("line").GetInt32());
                    Assert.Equal(columns[i++] + 1, range.GetProperty("end").GetProperty("character").GetInt32());
                }
            }
            Task run = connection.RunAsync(timeout.Token);
            try
            {
                await Request("initialize", strategy == null ? new { } : (object)new { initializationOptions = new { workspaceIndex = new { roots = new[] { root }, strategy, performanceTest = true } } });
                await Send("initialized", new { }); await Open(1); await Exact();
                async Task<long> Generation() => (await Request("workspace/executeCommand", new { command = "shaderlab.referenceStatus", arguments = new[] { Query() } })).GetProperty("result").GetProperty("generation").GetInt64();
                long generationBefore = await Generation();
                for (int repeat = 0; repeat < 5; repeat++)
                {
                    await Send("workspace/didChangeConfiguration", new { settings = strategy == null ? new { } : (object)new { workspaceIndex = new { roots = new[] { root }, strategy, performanceTest = true } } });
                }
                await Exact();
                Assert.Equal(generationBefore, await Generation());
                Assert.Equal(0, progressCount); // Superseded/paused builds never announce startup.
                Assert.False(server.IndexCompleted);
                var status = (await Request("workspace/executeCommand", new { command = "shaderlab.referenceStatus", arguments = new[] { Query() } })).GetProperty("result");
                Assert.Equal("Complete", status.GetProperty("state").GetString()); Assert.Equal("currentOwner", status.GetProperty("scope").GetString());
                Assert.True(status.TryGetProperty("timingsMs", out _));
                Assert.Equal(JsonValueKind.Array, status.GetProperty("rejectionDetails").ValueKind);
                await Send("textDocument/didChange", new { textDocument = new { uri, version = 2 }, contentChanges = new[] { new { text = text.Replace("return x", "return 1", StringComparison.Ordinal) } } });
                Assert.Single((await Request("textDocument/references", Query())).GetProperty("result").EnumerateArray());
                await Send("textDocument/didClose", new { textDocument = new { uri } }); await Open(3); await Exact();
                server.ReferenceResponsePrepared = () =>
                {
                    server.ReferenceResponsePrepared = null;
                    server.Documents.Change(uri, 4, new[] { new ShaderLab.Workspaces.DocumentChange(text + " ") });
                };
                Assert.Equal(-32801, (await Request("textDocument/references", Query())).GetProperty("error").GetProperty("code").GetInt32());
                long beforeVariant = await Generation();
                server.ReferenceResponsePrepared = () =>
                {
                    server.ReferenceResponsePrepared = null;
                    using var settings = JsonDocument.Parse("{\"unity\":{\"analysisVariant\":{\"mode\":\"symbolic\"}}}");
                    Assert.True(server.ApplyConfiguration(settings.RootElement));
                };
                Assert.Equal(-32801, (await Request("textDocument/references", Query())).GetProperty("error").GetProperty("code").GetInt32());
                Assert.True(await Generation() > beforeVariant);
                await Exact();
                long stable = await Generation();
                using (var invalid = JsonDocument.Parse("{\"unity\":{\"analysisVariant\":{\"definedMacros\":{\"A\":1},\"undefinedMacros\":[\"A\"]}}}"))
                { Assert.False(server.ApplyConfiguration(invalid.RootElement)); }
                Assert.Equal(stable, await Generation()); await Exact();
                var environmentBefore = (await Request("workspace/executeCommand", new { command = "shaderlab.setAnalysisVariant", arguments = new[] { new { platform = "desktop", definedMacros = new { SHADER_TARGET = 45, FEATURE = 7 } } } })).GetProperty("result").GetProperty("variantIdentity").GetString();
                stable = await Generation();
                await Send("workspace/didChangeConfiguration", new { settings = new { unity = new { analysisVariant = new { undefinedMacros = new string?[] { null } } } } });
                Assert.Equal(stable, await Generation()); await Exact();
                var invalidCommand = await Request("workspace/executeCommand", new { command = "shaderlab.setAnalysisVariant", arguments = new[] { new { undefinedMacros = new string?[] { null } } } });
                Assert.Equal(-32602, invalidCommand.GetProperty("error").GetProperty("code").GetInt32());
                Assert.Equal(stable, await Generation()); await Exact();
                var retained = (await Request("workspace/executeCommand", new { command = "shaderlab.referenceStatus", arguments = new[] { Query() } })).GetProperty("result");
                Assert.Equal(environmentBefore, retained.GetProperty("variantIdentity").GetString());
                await Request("shutdown", null); await Send("exit", new { }); await run.WaitAsync(timeout.Token);
            }
            finally { timeout.Cancel(); input.Complete(); try { await run; } catch (OperationCanceledException) { } Directory.Delete(root, true); }
        }
    }
}
