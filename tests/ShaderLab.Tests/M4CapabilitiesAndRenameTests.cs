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
    public sealed class M4CapabilitiesAndRenameTests
    {
        [Fact]
        public async Task DefaultInitializeAdvertisesReferencesAndServesLargeSingleDocumentReferences()
        {
            string root = Path.Combine(Path.GetTempPath(), "m4-refs-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                // >32 KB file (exceeds legacy 32 KB limit, within M4 256 KB single-doc budget).
                var sb = new StringBuilder();
                sb.AppendLine("// " + new string('a', 40000));
                sb.AppendLine("float computeWeight(float x) { return x * 0.5; }");
                sb.AppendLine("float run(float v) { return computeWeight(v) + computeWeight(1.0); }");
                string text = sb.ToString();
                string filePath = Path.Combine(root, "large_single.hlsl");
                File.WriteAllText(filePath, text);
                string uri = new Uri(filePath).AbsoluteUri;

                using var input = new MemoryStream();
                await WriteFrame(input, Request(1, "initialize", new { rootUri = new Uri(root).AbsoluteUri }));
                await WriteFrame(input, Notify("initialized", new { }));
                await WriteFrame(input, Notify("textDocument/didOpen", new { textDocument = new { uri, languageId = "hlsl", version = 1, text } }));
                await WriteFrame(input, Request(2, "textDocument/references", new
                {
                    textDocument = new { uri },
                    position = new { line = 1, character = 8 },
                    context = new { includeDeclaration = true }
                }));
                await WriteFrame(input, Request(3, "shutdown", null));
                await WriteFrame(input, Notify("exit", new { }));
                input.Position = 0;

                using var output = new MemoryStream();
                using var log = new StringWriter();
                var connection = new JsonRpcConnection(input, output, log);
                _ = new LspServer(connection, log);
                await connection.RunAsync(CancellationToken.None);

                var messages = await ReadAll(output);
                JsonElement initCaps = Result(messages, 1).GetProperty("capabilities");
                Assert.True(initCaps.GetProperty("referencesProvider").GetBoolean());
                Assert.True(initCaps.GetProperty("foldingRangeProvider").GetBoolean());
                Assert.True(initCaps.GetProperty("documentHighlightProvider").GetBoolean());
                Assert.True(initCaps.GetProperty("workspaceSymbolProvider").GetBoolean());
                Assert.Equal(JsonValueKind.Object, initCaps.GetProperty("documentLinkProvider").ValueKind);
                Assert.Equal(JsonValueKind.Object, initCaps.GetProperty("semanticTokensProvider").ValueKind);

                JsonElement refs = Result(messages, 2);
                Assert.Equal(3, refs.GetArrayLength());
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public async Task UnrelatedDocumentOpenDoesNotResetCompletedOnDemandIndex()
        {
            string indexedRoot = Path.Combine(Path.GetTempPath(), "m4-idx-in-" + Guid.NewGuid().ToString("N"));
            string outsideRoot = Path.Combine(Path.GetTempPath(), "m4-idx-out-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(indexedRoot);
            Directory.CreateDirectory(outsideRoot);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var input = new OrderedDispatchProtocolTests.Wire();
            using var output = new OrderedDispatchProtocolTests.Wire();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null);
            var server = new LspServer(connection, TextWriter.Null);
            connection.Register("test/completed", (_, _) => Task.FromResult(JsonSerializer.SerializeToElement(server.IndexCompleted)));
            Task run = connection.RunAsync(timeout.Token);
            try
            {
                File.WriteAllText(Path.Combine(indexedRoot, "a.hlsl"), "float helper() { return 1.0; }\n");
                string outsideFile = Path.Combine(outsideRoot, "unrelated.hlsl");
                File.WriteAllText(outsideFile, "float other() { return 2.0; }\n");
                string outsideUri = new Uri(outsideFile).AbsoluteUri;

                int id = 0;
                async Task<JsonElement> Req(string method, object? p)
                {
                    int reqId = ++id;
                    await MessageFraming.WriteAsync(input, Encoding.UTF8.GetBytes(Request(reqId, method, p)), timeout.Token);
                    while (true)
                    {
                        byte[]? body = await MessageFraming.ReadAsync(output, timeout.Token);
                        Assert.NotNull(body);
                        using var doc = JsonDocument.Parse(body!);
                        if (doc.RootElement.TryGetProperty("id", out var found) && found.GetInt32() == reqId)
                        { return doc.RootElement.Clone(); }
                    }
                }
                async Task Send(string method, object p) =>
                    await MessageFraming.WriteAsync(input, Encoding.UTF8.GetBytes(Notify(method, p)), timeout.Token);

                // Omit strategy to verify default is onDemand.
                await Req("initialize", new { initializationOptions = new { workspaceIndex = new { roots = new[] { indexedRoot } } } });
                await Send("initialized", new { });
                bool completed = false;
                for (int i = 0; i < 200 && !completed; i++)
                {
                    completed = (await Req("test/completed", new { })).GetProperty("result").GetBoolean();
                    if (!completed) { await Task.Delay(10, timeout.Token); }
                }
                Assert.True(completed);

                // Opening an unrelated document outside indexedRoot must keep IndexCompleted == true immediately.
                await Send("textDocument/didOpen", new { textDocument = new { uri = outsideUri, languageId = "hlsl", version = 1, text = "float other() { return 2.0; }\n" } });
                Assert.True((await Req("test/completed", new { })).GetProperty("result").GetBoolean());

                await Req("shutdown", null);
                await Send("exit", new { });
                await run.WaitAsync(timeout.Token);
            }
            finally
            {
                timeout.Cancel();
                input.Complete();
                try { await run; } catch (OperationCanceledException) { }
                Directory.Delete(indexedRoot, true);
                Directory.Delete(outsideRoot, true);
            }
        }

        [Fact]
        public void LocalRenameSupportsUrpStyleVectorsPragmasStructsSwizzlesIntrinsicsAndStandaloneHeaderGuards()
        {
            const string shader =
                "Shader \"Custom/UrpSample\" {\n" +
                "SubShader {\n" +
                "Pass {\n" +
                "HLSLPROGRAM\n" +
                "#pragma vertex vert\n" +
                "#pragma fragment frag\n" +
                "#pragma target 3.5\n" +
                "struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };\n" +
                "float4 frag(Varyings input) : SV_Target {\n" +
                "    half3 baseColor = half3(input.uv.x, input.uv.y, 1.0);\n" +
                "    float arr[2] = { 0.5, 1.0 };\n" +
                "    float weight = saturate(dot(baseColor.rgb, half3(0.3, 0.6, 0.1))) * arr[0];\n" +
                "    [unroll]\n" +
                "    for (int i = 0; i < 2; i++) { weight = lerp(weight, arr[i], 0.5); }\n" +
                "    switch (0) { case 0: baseColor = baseColor * weight; break; default: break; }\n" +
                "    return float4(baseColor, 1.0);\n" +
                "}\n" +
                "ENDHLSL\n" +
                "} } }\n";

            var store = new DocumentStore();
            store.Open("file:///urp.shader", "shaderlab", shader, 1);
            var analysis = new DocumentAnalysis(store.Get("file:///urp.shader")!);

            var colorProof = LocalRenameProvider.Prepare(analysis, shader.IndexOf("baseColor", StringComparison.Ordinal), CancellationToken.None);
            Assert.NotNull(colorProof);
            Assert.Equal(5, colorProof!.Spans.Count);
            Assert.True(LocalRenameProvider.CanRename(colorProof, "albedoColor", CancellationToken.None));

            var weightProof = LocalRenameProvider.Prepare(analysis, shader.IndexOf("weight", StringComparison.Ordinal), CancellationToken.None);
            Assert.NotNull(weightProof);
            Assert.Equal(4, weightProof!.Spans.Count);
            Assert.True(LocalRenameProvider.CanRename(weightProof, "blendFactor", CancellationToken.None));

            // Standalone .hlsl with file header include guard and #include
            const string hlsl =
                "#ifndef SAMPLE_LIGHTING_INCLUDED\n" +
                "#define SAMPLE_LIGHTING_INCLUDED\n" +
                "#include \"Core.hlsl\"\n" +
                "half3 ComputeTint(half3 normalWS) {\n" +
                "    half3 diffuse = saturate(normalWS.xyz);\n" +
                "    return diffuse * 0.5;\n" +
                "}\n" +
                "#endif\n";
            store.Open("file:///lighting.hlsl", "hlsl", hlsl, 1);
            var hlslAnalysis = new DocumentAnalysis(store.Get("file:///lighting.hlsl")!);
            var diffuseProof = LocalRenameProvider.Prepare(hlslAnalysis, hlsl.IndexOf("diffuse", StringComparison.Ordinal), CancellationToken.None);
            Assert.NotNull(diffuseProof);
            Assert.Equal(2, diffuseProof!.Spans.Count);
            Assert.True(LocalRenameProvider.CanRename(diffuseProof, "litColor", CancellationToken.None));
            Assert.False(LocalRenameProvider.CanRename(diffuseProof, "normalWS", CancellationToken.None));
        }

        [Fact]
        public async Task Imp15ProtocolEndpointsWorkEndToEnd()
        {
            string root = Path.Combine(Path.GetTempPath(), "m4-imp15-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string incPath = Path.Combine(root, "Common.hlsl");
                string unopenedPath = Path.Combine(root, "Background.hlsl");
                string shaderPath = Path.Combine(root, "Main.shader");
                File.WriteAllText(incPath, "struct LightingInfo {\n    float3 radiance;\n};\nfloat ComputeRadiance(float x) { return x; }\n");
                File.WriteAllText(unopenedPath, "struct UnopenedStruct {\n    float v;\n};\nfloat UnopenedHelper(float a) { return a; }\n");
                string shaderText =
                    "Shader \"M4/Demo\" {\n" +
                    "    Properties {\n" +
                    "        _MainColor (\"Main Color\", Color) = (1,1,1,1)\n" +
                    "    }\n" +
                    "    SubShader {\n" +
                    "        Pass {\n" +
                    "            HLSLPROGRAM\n" +
                    "            #include \"Common.hlsl\"\n" +
                    "            #define MY_SCALE 2.0\n" +
                    "            // comment line 1\n" +
                    "            // comment line 2\n" +
                    "            #if defined(USE_EXTRA)\n" +
                    "            float extraFunc() { return 1.0; }\n" +
                    "            #else\n" +
                    "            float fallbackFunc() { return 0.0; }\n" +
                    "            #endif\n" +
                    "            struct SurfaceData {\n" +
                    "                float3 albedo;\n" +
                    "            };\n" +
                    "            float4 _MainColor;\n" +
                    "            float4 frag(float2 uv : TEXCOORD0) : SV_Target {\n" +
                    "                float localVal = saturate(uv.x) * MY_SCALE;\n" +
                    "                localVal = localVal + _MainColor.r;\n" +
                    "                return float4(localVal, 0, 0, 1);\n" +
                    "            }\n" +
                    "            ENDHLSL\n" +
                    "        }\n" +
                    "    }\n" +
                    "}\n";
                File.WriteAllText(shaderPath, shaderText);
                string shaderUri = new Uri(shaderPath).AbsoluteUri;
                string incUri = new Uri(incPath).AbsoluteUri;
                string unopenedUri = new Uri(unopenedPath).AbsoluteUri;

                using var input = new MemoryStream();
                await WriteFrame(input, Request(1, "initialize", new
                {
                    rootUri = new Uri(root).AbsoluteUri,
                    initializationOptions = new { includes = new { projectRoot = root } }
                }));
                await WriteFrame(input, Notify("initialized", new { }));
                await WriteFrame(input, Notify("textDocument/didOpen", new { textDocument = new { uri = shaderUri, languageId = "shaderlab", version = 1, text = shaderText } }));
                await WriteFrame(input, Request(2, "textDocument/documentLink", new { textDocument = new { uri = shaderUri } }));
                await WriteFrame(input, Request(3, "textDocument/foldingRange", new { textDocument = new { uri = shaderUri } }));
                int localValLine = shaderText.Split('\n').Select((l, i) => (l, i)).First(p => p.l.Contains("float localVal")).i;
                int localValChar = shaderText.Split('\n')[localValLine].IndexOf("localVal", StringComparison.Ordinal) + 2;
                await WriteFrame(input, Request(4, "textDocument/documentHighlight", new
                {
                    textDocument = new { uri = shaderUri },
                    position = new { line = localValLine, character = localValChar }
                }));
                await WriteFrame(input, Request(5, "textDocument/semanticTokens/full", new { textDocument = new { uri = shaderUri } }));
                await WriteFrame(input, Request(6, "workspace/symbol", new { query = "Unopened" }));
                await WriteFrame(input, Request(7, "workspace/symbol", new { query = "SurfaceData" }));
                await WriteFrame(input, Request(8, "shutdown", null));
                await WriteFrame(input, Notify("exit", new { }));
                input.Position = 0;

                using var output = new MemoryStream();
                using var log = new StringWriter();
                var connection = new JsonRpcConnection(input, output, log);
                _ = new LspServer(connection, log);
                await connection.RunAsync(CancellationToken.None);

                var messages = await ReadAll(output);
                Assert.DoesNotContain(messages, m => m.TryGetProperty("error", out _));

                // 1. DocumentLink
                var links = Result(messages, 2).EnumerateArray().ToArray();
                var link = Assert.Single(links);
                Assert.Equal(incUri, link.GetProperty("target").GetString());
                Assert.Equal(7, link.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());

                // 2. FoldingRange
                var folds = Result(messages, 3).EnumerateArray().ToArray();
                Assert.True(folds.Length >= 8);
                Assert.All(folds, f => Assert.True(f.GetProperty("endLine").GetInt32() > f.GetProperty("startLine").GetInt32()));
                Assert.Contains(folds, f => f.TryGetProperty("kind", out var k) && k.GetString() == "comment");
                Assert.Contains(folds, f => f.TryGetProperty("kind", out var k) && k.GetString() == "region");

                // 3. DocumentHighlight (decl=Write, lhs=Write, rhs+return=Read -> 4 total)
                var highlights = Result(messages, 4).EnumerateArray().ToArray();
                Assert.Equal(4, highlights.Length);
                Assert.Equal(2, highlights.Count(h => h.GetProperty("kind").GetInt32() == 3)); // Write
                Assert.Equal(2, highlights.Count(h => h.GetProperty("kind").GetInt32() == 2)); // Read

                // 4. SemanticTokens
                var data = Result(messages, 5).GetProperty("data").EnumerateArray().Select(e => e.GetInt32()).ToArray();
                Assert.True(data.Length >= 50 && data.Length % 5 == 0);
                for (int i = 0; i < data.Length; i += 5)
                {
                    Assert.True(data[i] >= 0);     // deltaLine >= 0
                    Assert.True(data[i + 1] >= 0); // deltaStart >= 0
                    Assert.True(data[i + 2] > 0);  // length > 0
                    Assert.InRange(data[i + 3], 0, SemanticTokensProvider.TokenTypes.Length - 1);
                }

                // 5. WorkspaceSymbol (unopened disk file + open document)
                var unopenedSyms = Result(messages, 6).EnumerateArray().ToArray();
                Assert.Contains(unopenedSyms, s => s.GetProperty("name").GetString() == "UnopenedStruct" && s.GetProperty("location").GetProperty("uri").GetString() == unopenedUri);
                Assert.Contains(unopenedSyms, s => s.GetProperty("name").GetString() == "UnopenedHelper" && s.GetProperty("location").GetProperty("uri").GetString() == unopenedUri);

                var openSyms = Result(messages, 7).EnumerateArray().ToArray();
                Assert.Contains(openSyms, s => s.GetProperty("name").GetString() == "SurfaceData" && s.GetProperty("location").GetProperty("uri").GetString() == shaderUri);
                Assert.DoesNotContain("handler failed", log.ToString());
            }
            finally { Directory.Delete(root, true); }
        }

        private static string Request(int id, string method, object? parameters) =>
            JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters });

        private static string Notify(string method, object parameters) =>
            JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters });

        private static Task WriteFrame(Stream stream, string payload) =>
            MessageFraming.WriteAsync(stream, Encoding.UTF8.GetBytes(payload), CancellationToken.None);

        private static async Task<List<JsonElement>> ReadAll(MemoryStream output)
        {
            output.Position = 0;
            var messages = new List<JsonElement>();
            byte[]? body;
            while ((body = await MessageFraming.ReadAsync(output, CancellationToken.None)) != null)
            {
                using var doc = JsonDocument.Parse(body);
                messages.Add(doc.RootElement.Clone());
            }
            return messages;
        }

        private static JsonElement Result(List<JsonElement> messages, int id) =>
            messages.Single(m => m.TryGetProperty("id", out var v) && v.ValueKind == JsonValueKind.Number && v.GetInt32() == id).GetProperty("result");
    }
}
