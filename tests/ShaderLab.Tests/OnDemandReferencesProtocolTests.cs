using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.LanguageServer;
using ShaderLab.LanguageServer.Protocol;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class OnDemandReferencesProtocolTests
    {
        [Theory]
        [InlineData(null)]
        [InlineData("passes")]
        [InlineData("io")]
        [InlineData("budget")]
        [InlineData("conditional")]
        public async Task OptInReferencesExactProjectionAndDependencyCommitBarrier(string? failure)
        {
            string root = Path.Combine(Path.GetTempPath(), "on-demand-protocol-" + Guid.NewGuid()); Directory.CreateDirectory(root);
            string header = Path.Combine(root, "shared.hlsl"), main = Path.Combine(root, "main.hlsl");
            File.WriteAllText(header, "float f(){return 1;}"); File.WriteAllText(main, "#include \"shared.hlsl\"\nfloat g(){return f();}");
            string uri = new Uri(header).AbsoluteUri;
            string large = Path.Combine(root, "large.hlsl");
            bool passes = failure == "passes";
            string shaderText = "Shader \"X\" { SubShader { Pass { HLSLPROGRAM\nfloat f(float x){return x;} float g(){return f(1);}\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat sibling(){return 2;}\nENDHLSL\n} } }";
            if (passes) { main = Path.Combine(root, "main.shader"); File.WriteAllText(main, shaderText); uri = new Uri(main).AbsoluteUri; }
            if (failure == "conditional") { File.WriteAllText(header, "#if defined(TRACE_FAILURE)\n#error PRIVATE_ERROR_BODY\n#endif\nfloat f(){return 1;}"); }
            if (failure == "io") { Directory.Delete(root, true); }
            if (failure == "budget") { File.WriteAllText(large, new string(' ', 16 * 1024 * 1024 + 1)); }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var input = new OrderedDispatchProtocolTests.Wire(); using var output = new OrderedDispatchProtocolTests.Wire();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null); var server = new LspServer(connection, TextWriter.Null);
            connection.Register("test/status", (_, _) => Task.FromResult(JsonSerializer.SerializeToElement(server.IndexCompleted)));
            connection.Register("test/failed", (_, _) => Task.FromResult(JsonSerializer.SerializeToElement(server.IndexDiscoveryFailureReason != null)));
            void Restart() => typeof(LspServer).GetMethod("RestartIndex", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(server, null);
            int id = 0;
            JsonElement discoveryReady = default;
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
                    if (document.RootElement.TryGetProperty("method", out var methodName) && methodName.GetString() == "shaderlab/indexProgress")
                    {
                        var progress = document.RootElement.GetProperty("params");
                        if (progress.GetProperty("state").GetString() == "discoveryReady") { discoveryReady = progress.Clone(); }
                    }
                    if (document.RootElement.TryGetProperty("id", out var found) && found.GetInt32() == request) { return document.RootElement.Clone(); }
                }
            }
            object Query() => new { textDocument = new { uri }, position = new { line = passes ? 1 : 0, character = passes ? 14 : 6 }, context = new { includeDeclaration = true } };
            Task run = connection.RunAsync(timeout.Token);
            try
            {
                await Request("initialize", new { initializationOptions = new { unity = new { analysisVariant = new { mode = "symbolic" } }, includes = new { projectRoot = root }, workspaceIndex = new { roots = new[] { root }, strategy = "onDemand", performanceTest = true } } });
                await Send("initialized", new { });
                if (failure != null && !passes && failure != "conditional")
                {
                    while (!(await Request("test/failed", new { })).GetProperty("result").GetBoolean()) { await Task.Delay(10, timeout.Token); }
                    var failed = await Request("textDocument/references", Query());
                    Assert.Empty(failed.GetProperty("result").EnumerateArray());
                    var failedStatus = (await Request("workspace/executeCommand", new { command = "shaderlab.referenceStatus", arguments = new[] { Query() } })).GetProperty("result");
                    Assert.Equal("Partial", failedStatus.GetProperty("state").GetString());
                    Assert.Contains("DiscoveryIncomplete", failedStatus.GetProperty("gaps").GetString());
                    Assert.False(string.IsNullOrEmpty(failedStatus.GetProperty("reason").GetString()));
                    server.ReferenceResponsePrepared = () => { server.ReferenceResponsePrepared = null; Restart(); };
                    Assert.Equal(-32801, (await Request("textDocument/references", Query())).GetProperty("error").GetProperty("code").GetInt32());
                    Directory.CreateDirectory(root);
                    if (File.Exists(large)) { File.Delete(large); }
                    File.WriteAllText(header, "float f(){return 1;}");
                    File.WriteAllText(main, "#include \"shared.hlsl\"\nfloat g(){return f();}");
                    Restart();
                }
                while (!(await Request("test/status", new { })).GetProperty("result").GetBoolean()) { await Task.Delay(10, timeout.Token); }
                if (failure == "conditional")
                {
                    var trace = (await Request("workspace/executeCommand", new { command = "shaderlab.referenceStatus", arguments = new[] { Query() } })).GetProperty("result");
                    Assert.NotEqual("Complete", trace.GetProperty("state").GetString());
                    Assert.Equal(0, trace.GetProperty("count").GetInt32());
                    bool found = false;
                    foreach (var detail in trace.GetProperty("rejectionDetails").EnumerateArray())
                    {
                        if (!detail.TryGetProperty("failureKind", out var kind)) { continue; }
                        found = true;
                        Assert.Equal("CompilerError", kind.GetString());
                        Assert.Equal(uri, detail.GetProperty("uri").GetString());
                        Assert.Equal(27, detail.GetProperty("span").GetProperty("start").GetInt32());
                        Assert.Equal("defined(TRACE_FAILURE)", detail.GetProperty("condition").GetString());
                    }
                    Assert.True(found);
                    Assert.DoesNotContain("PRIVATE_ERROR_BODY", trace.GetRawText());
                    await Request("shutdown", null); await Send("exit", new { }); await run.WaitAsync(timeout.Token);
                    return;
                }
                if (passes)
                {
                    await Send("textDocument/didOpen", new { textDocument = new { uri, languageId = "shaderlab", version = 1, text = shaderText } });
                    int observed = 0;
                    server.ReferenceFallbackAnalyzed = (embedded, programs) => { Assert.Equal(0, embedded); Assert.Equal(1, programs); observed++; };
                    var local = (await Request("textDocument/references", Query())).GetProperty("result");
                    Assert.Equal(2, local.GetArrayLength());
                    foreach (var location in local.EnumerateArray())
                    {
                        Assert.Equal(uri, location.GetProperty("uri").GetString());
                        var range = location.GetProperty("range");
                        Assert.Equal(1, range.GetProperty("start").GetProperty("line").GetInt32());
                        int start = range.GetProperty("start").GetProperty("character").GetInt32();
                        Assert.Contains(start, new[] { 14, 24 });
                        Assert.Equal(start + 1, range.GetProperty("end").GetProperty("character").GetInt32());
                    }
                    Assert.Equal(1, observed);
                    var functionQuery = new { textDocument = new { uri }, position = new { line = 1, character = 6 }, context = new { includeDeclaration = true } };
                    var functions = (await Request("textDocument/references", functionQuery)).GetProperty("result");
                    Assert.Equal(2, functions.GetArrayLength());
                    int call = shaderText.Split('\n')[1].IndexOf("return f", StringComparison.Ordinal) + 7;
                    var actual = System.Linq.Enumerable.OrderBy(System.Linq.Enumerable.Select(functions.EnumerateArray(), l => l.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32()), x => x);
                    Assert.Equal(new[] { 6, call }, actual);
                    Assert.Equal(2, observed);
                    await Request("shutdown", null); await Send("exit", new { }); await run.WaitAsync(timeout.Token);
                    return;
                }
                var response = await Request("textDocument/references", Query());
                Assert.False(response.TryGetProperty("error", out _), response.ToString());
                var locations = response.GetProperty("result"); Assert.Equal(2, locations.GetArrayLength());
                foreach (var location in locations.EnumerateArray())
                {
                    bool declaration = location.GetProperty("uri").GetString() == uri;
                    Assert.Equal(declaration ? uri : new Uri(main).AbsoluteUri, location.GetProperty("uri").GetString());
                    var range = location.GetProperty("range");
                    Assert.Equal(declaration ? 0 : 1, range.GetProperty("start").GetProperty("line").GetInt32());
                    Assert.Equal(declaration ? 6 : 17, range.GetProperty("start").GetProperty("character").GetInt32());
                    Assert.Equal(declaration ? 0 : 1, range.GetProperty("end").GetProperty("line").GetInt32());
                    Assert.Equal(declaration ? 7 : 18, range.GetProperty("end").GetProperty("character").GetInt32());
                }
                var status = (await Request("workspace/executeCommand", new { command = "shaderlab.referenceStatus", arguments = new[] { Query() } })).GetProperty("result");
                Assert.Equal("Partial", status.GetProperty("state").GetString());
                Assert.Equal("discovery", discoveryReady.GetProperty("phase").GetString());
                Assert.Equal("Unknown", discoveryReady.GetProperty("coverage").GetString());
                Assert.Equal(discoveryReady.GetProperty("generation").GetInt64(), status.GetProperty("generation").GetInt64());
                Assert.Equal("queryAnalysis", status.GetProperty("phase").GetString());
                Assert.Equal(2, status.GetProperty("rejections").GetProperty("semanticBuilds").GetInt32());
                // Warm queries can use retained aggregate proof without touching the LRU.
                Assert.Equal(2, status.GetProperty("rejections").GetProperty("aggregateProcessedPrograms").GetInt32());
                Assert.Equal(0, status.GetProperty("rejections").GetProperty("newContextsThisRequest").GetInt32());
                server.ReferenceResponsePrepared = () =>
                {
                    server.ReferenceResponsePrepared = null;
                    typeof(LspServer).GetMethod("RestartIndex", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(server, null);
                };
                Assert.Equal(-32801, (await Request("textDocument/references", Query())).GetProperty("error").GetProperty("code").GetInt32());
                while (!(await Request("test/status", new { })).GetProperty("result").GetBoolean()) { await Task.Delay(10, timeout.Token); }
                server.ReferenceResponsePrepared = () => { server.ReferenceResponsePrepared = null; File.WriteAllText(header, "float f(){return 2;}"); };
                Assert.Equal(-32801, (await Request("textDocument/references", Query())).GetProperty("error").GetProperty("code").GetInt32());
                await Request("shutdown", null); await Send("exit", new { }); await run.WaitAsync(timeout.Token);
            }
            finally
            {
                timeout.Cancel(); input.Complete(); try { await run; } catch (OperationCanceledException) { }
                Directory.Delete(root, true);
            }
        }
    }
}
