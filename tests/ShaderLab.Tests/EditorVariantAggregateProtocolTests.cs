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
    public sealed class EditorVariantAggregateProtocolTests
    {
        [Theory]
        [InlineData("legacy")]
        [InlineData("onDemand")]
        public async Task CompletedIndexesKeepExactReferencesAcrossProgramConflictAndRecovery(string strategy)
        {
            string root = Path.Combine(Path.GetTempPath(), "editor-aggregate-" + Guid.NewGuid());
            Directory.CreateDirectory(root);
            const string header = "float f(){return 1;}\n";
            const string text = "Shader \"X\" { SubShader { Pass { HLSLPROGRAM\n#pragma multi_compile A B\n#include \"shared.hlsl\"\nfloat g(){return f();}\nENDHLSL\n} } }";
            string headerUri = new Uri(Path.Combine(root, "shared.hlsl")).AbsoluteUri;
            string mainUri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
            File.WriteAllText(Path.Combine(root, "shared.hlsl"), header);
            File.WriteAllText(Path.Combine(root, "main.shader"), text);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var input = new OrderedDispatchProtocolTests.Wire();
            using var output = new OrderedDispatchProtocolTests.Wire();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null);
            var server = new LspServer(connection, TextWriter.Null);
            connection.Register("test/completed", (_, _) => Task.FromResult(JsonSerializer.SerializeToElement(server.IndexCompleted)));
            int id = 0;
            async Task Send(string method, object? parameters, int? request = null)
            {
                string json = request.HasValue ? JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters, id = request.Value }) : JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters });
                await MessageFraming.WriteAsync(input, Encoding.UTF8.GetBytes(json), timeout.Token);
            }
            async Task<JsonElement> Request(string method, object? parameters)
            {
                int request = ++id;
                await Send(method, parameters, request);
                while (true)
                {
                    using var response = JsonDocument.Parse((await MessageFraming.ReadAsync(output, timeout.Token))!);
                    if (response.RootElement.TryGetProperty("id", out var found) && found.GetInt32() == request)
                    {
                        Assert.False(response.RootElement.TryGetProperty("error", out _), response.RootElement.ToString());
                        return response.RootElement.GetProperty("result").Clone();
                    }
                }
            }
            var query = new { textDocument = new { uri = headerUri }, position = new { line = 0, character = 6 }, context = new { includeDeclaration = true } };
            Task run = connection.RunAsync(timeout.Token);
            try
            {
                await Request("initialize", new { initializationOptions = new { includes = new { projectRoot = root }, workspaceIndex = new { roots = new[] { root }, strategy } } });
                await Send("initialized", new { });
                foreach (bool conflict in new[] { false, true, false })
                {
                    await Request("workspace/executeCommand", new { command = "shaderlab.setAnalysisVariant", arguments = new object[] { conflict ? new { mode = "editor", definedMacros = new { A = 1, B = 1 } } : (object)new { mode = "editor" } } });
                    while (!(await Request("test/completed", new { })).GetBoolean()) { await Task.Delay(10, timeout.Token); }
                    var locations = await Request("textDocument/references", query);
                    var actual = locations.EnumerateArray().Select(l => (l.GetProperty("uri").GetString()!, l.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32(), l.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32(), l.GetProperty("range").GetProperty("end").GetProperty("line").GetInt32(), l.GetProperty("range").GetProperty("end").GetProperty("character").GetInt32())).OrderBy(l => l.Item1).ToArray();
                    // Header remains an independent accepted entry even when the Program conflicts.
                    var expected = conflict ? new[] { (headerUri, 0, 6, 0, 7) } : new[] { (headerUri, 0, 6, 0, 7), (mainUri, 3, 17, 3, 18) };
                    Assert.Equal(expected.OrderBy(l => l.Item1), actual);
                }
                await Request("shutdown", null); await Send("exit", new { }); await run.WaitAsync(timeout.Token);
            }
            finally
            {
                timeout.Cancel(); input.Complete();
                try { await run; } catch (OperationCanceledException) { }
                Directory.Delete(root, true);
            }
        }
    }
}
