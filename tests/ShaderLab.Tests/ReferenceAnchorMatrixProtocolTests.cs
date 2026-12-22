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
    public sealed class ReferenceAnchorMatrixProtocolTests
    {
        [Theory]
        [InlineData("onDemand", false)]
        [InlineData("onDemand", true)]
        public async Task OpenedSharedFunctionAllAnchorFilterOrders(string strategy, bool reverse)
        {
            string root = Path.Combine(Path.GetTempPath(), "editor-aggregate-" + Guid.NewGuid());
            Directory.CreateDirectory(root);
            const string text = "Shader \"X\" { SubShader { HLSLINCLUDE\nfloat shared(){return 1;}\nENDHLSL\nPass { HLSLPROGRAM\nfloat a(){return shared();}\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b(){return shared();}\nENDHLSL\n} } }";
            string mainUri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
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
            Task run = connection.RunAsync(timeout.Token);
            try
            {
                await Request("initialize", new { initializationOptions = new { includes = new { projectRoot = root }, workspaceIndex = new { roots = new[] { root }, strategy } } });
                await Send("initialized", new { });
                await Send("textDocument/didOpen", new { textDocument = new { uri = mainUri, languageId = "shaderlab", version = 1, text } });
                while (!(await Request("test/completed", new { })).GetBoolean()) { await Task.Delay(10, timeout.Token); }
                var anchors = new[] { (1, 6), (4, 17), (7, 17) };
                foreach (bool include in reverse ? new[] { false, true, false } : new[] { true, false })
                foreach (var anchor in reverse ? anchors.Reverse() : anchors)
                {
                    JsonElement locations = default;
                    for (int repeat = 0; repeat < 4; repeat++)
                        locations = await Request("textDocument/references", new { textDocument = new { uri = mainUri }, position = new { line = anchor.Item1, character = anchor.Item2 }, context = new { includeDeclaration = include } });
                    var actual = locations.EnumerateArray().Select(l => (l.GetProperty("uri").GetString(), l.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32(), l.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32(), l.GetProperty("range").GetProperty("end").GetProperty("character").GetInt32())).OrderBy(l => l.Item2);
                    Assert.Equal(anchors.Skip(include ? 0 : 1).Select(a => ((string?)mainUri, a.Item1, a.Item2, a.Item2 + 6)), actual);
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
