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
    public sealed class ReferenceCoverageProtocolTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task UnopenedCrossfileCompleteStatusAndMoveDeleteOverlayLifecycle(bool automaticUnity)
        {
            string root = Path.Combine(Path.GetTempPath(), "reference-protocol-" + Guid.NewGuid()); Directory.CreateDirectory(root);
            string versionPath = Path.Combine(root, "ProjectSettings", "ProjectVersion.txt");
            if (automaticUnity)
            {
                Directory.CreateDirectory(Path.Combine(root, "Assets")); Directory.CreateDirectory(Path.Combine(root, "Packages")); Directory.CreateDirectory(Path.Combine(root, "ProjectSettings"));
                File.WriteAllText(versionPath, "m_EditorVersion: 2022.3.17f1\n");
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var input = new OrderedDispatchProtocolTests.Wire(); using var output = new OrderedDispatchProtocolTests.Wire();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null); var server = new LspServer(connection, TextWriter.Null);
            const string header = "float shared;\n";
            string headerPath = Path.Combine(root, "header.hlsl"); File.WriteAllText(headerPath, header);
            string aPath = Path.Combine(root, "a.shader"), bPath = Path.Combine(root, "b.shader");
            const string shader = "Shader \"X\" {SubShader {Pass {HLSLPROGRAM\n#include \"header.hlsl\"\nfloat f(){return shared;}\nENDHLSL\n}}}";
            File.WriteAllText(aPath, shader); File.WriteAllText(bPath, shader);
            string uri = new Uri(headerPath).AbsoluteUri;
            object Query(bool declarations) => new { textDocument = new { uri }, position = new { line = 0, character = 7 }, context = new { includeDeclaration = declarations } };
            int id = 0;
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
                    if (document.RootElement.TryGetProperty("id", out var found) && found.GetInt32() == request)
                    { Assert.False(document.RootElement.TryGetProperty("error", out _), document.RootElement.ToString()); return document.RootElement.GetProperty("result").Clone(); }
                }
            }
            async Task<JsonElement> Status(bool declarations = true) => await Request("workspace/executeCommand", new { command = "shaderlab.referenceStatus", arguments = new[] { Query(declarations) } });
            async Task WaitComplete(int count)
            {
                for (int i = 0; i < 300; i++)
                {
                    var status = await Status();
                    if (status.GetProperty("state").GetString() == "Complete") { Assert.Equal(count, status.GetProperty("count").GetInt32()); return; }
                }
                Assert.Fail("Idle index never reached complete.");
            }
            Task run = connection.RunAsync(timeout.Token);
            try
            {
                await Request("initialize", new { rootUri = new Uri(root).AbsoluteUri, initializationOptions = new { includes = automaticUnity ? (object)"auto" : new { projectRoot = root }, workspaceIndex = new { roots = new[] { root }, strategy = "legacy" } } });
                await Send("initialized", new { }); await WaitComplete(3);
                if (automaticUnity)
                {
                    DateTime stamp = File.GetLastWriteTimeUtc(versionPath);
                    File.WriteAllText(versionPath, "m_EditorVersion: 2022.3.18f1\n"); File.SetLastWriteTimeUtc(versionPath, stamp);
                    Assert.Equal("Building", (await Status()).GetProperty("state").GetString());
                    await WaitComplete(3);
                    File.WriteAllText(versionPath, "m_EditorVersion: 2022.3.19f1\n"); File.SetLastWriteTimeUtc(versionPath, stamp);
                    Assert.Empty((await Request("textDocument/references", Query(true))).EnumerateArray());
                    await WaitComplete(3);
                    server.ReferenceResponsePrepared = () =>
                    {
                        server.ReferenceResponsePrepared = null;
                        File.WriteAllText(versionPath, "m_EditorVersion: 2022.3.20f1" + Environment.NewLine);
                        File.SetLastWriteTimeUtc(versionPath, stamp);
                    };
                    int lateRequest = ++id;
                    await Send("textDocument/references", Query(true), lateRequest);
                    using (var late = JsonDocument.Parse((await MessageFraming.ReadAsync(output, timeout.Token))!))
                    {
                        Assert.Equal(lateRequest, late.RootElement.GetProperty("id").GetInt32());
                        Assert.Equal(-32801, late.RootElement.GetProperty("error").GetProperty("code").GetInt32());
                    }
                    await WaitComplete(3);
                }
                Assert.Equal(0, server.Documents.Count);
                var references = await Request("textDocument/references", Query(false)); Assert.Equal(2, references.GetArrayLength());
                Assert.All(references.EnumerateArray(), location => { Assert.True(location.TryGetProperty("range", out _)); Assert.False(location.TryGetProperty("state", out _)); });
                string moved = Path.Combine(root, "moved.shader"); File.Move(bPath, moved);
                Assert.Equal("Stale", (await Status()).GetProperty("state").GetString());
                await Request("workspace/executeCommand", new { command = "shaderlab.rescanDependencies" }); await WaitComplete(3);
                references = await Request("textDocument/references", Query(false));
                Assert.Contains(references.EnumerateArray(), location => location.GetProperty("uri").GetString() == new Uri(moved).AbsoluteUri);
                File.Delete(moved); await Request("workspace/executeCommand", new { command = "shaderlab.rescanDependencies" }); await WaitComplete(2);
                string overlayUri = new Uri(Path.Combine(root, "overlay.shader")).AbsoluteUri;
                await Send("textDocument/didOpen", new { textDocument = new { uri = overlayUri, languageId = "shaderlab", version = 1, text = shader } }); await WaitComplete(3);
                await Send("textDocument/didChange", new { textDocument = new { uri = overlayUri, version = 2 }, contentChanges = new[] { new { text = shader.Replace("return shared", "return 1", StringComparison.Ordinal) } } }); await WaitComplete(2);
                await Send("textDocument/didClose", new { textDocument = new { uri = overlayUri } }); await WaitComplete(2);
                File.WriteAllText(Path.Combine(root, "unknown.shader"), "Shader \"Unknown\" {SubShader {Pass {HLSLPROGRAM\n#include \"missing.hlsl\"\nfloat value;\nENDHLSL\n}}}");
                await Request("workspace/executeCommand", new { command = "shaderlab.rescanDependencies" });
                JsonElement partial = default;
                for (int i = 0; i < 300; i++)
                {
                    partial = await Status();
                    if (partial.GetProperty("state").GetString() == "Partial") { break; }
                }
                Assert.Equal("Partial", partial.GetProperty("state").GetString());
                Assert.Equal(2, partial.GetProperty("count").GetInt32());
                Assert.Contains("UnknownDependency", partial.GetProperty("gaps").GetString());
                Assert.Equal(2, (await Request("textDocument/references", Query(true))).GetArrayLength());
                Assert.Equal(1, (await Request("textDocument/references", Query(false))).GetArrayLength());
                Assert.Equal(1, (await Status(false)).GetProperty("count").GetInt32());
                await Send("workspace/didChangeConfiguration", new { settings = new { workspaceIndex = (object?)null } });
                Assert.Equal("Disabled", (await Status()).GetProperty("state").GetString());
                await Request("shutdown", null); await Send("exit", new { }); await run.WaitAsync(timeout.Token);
            }
            finally { timeout.Cancel(); input.Complete(); try { await run; } catch (OperationCanceledException) { } Directory.Delete(root, true); }
        }
    }
}
