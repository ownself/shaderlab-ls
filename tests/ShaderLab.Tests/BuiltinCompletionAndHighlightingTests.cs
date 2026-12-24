using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    public sealed class BuiltinCompletionAndHighlightingTests
    {
        private static async Task WriteFrame(Stream stream, object payload)
        {
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(payload);
            byte[] header = System.Text.Encoding.ASCII.GetBytes($"Content-Length: {json.Length}\r\n\r\n");
            await stream.WriteAsync(header);
            await stream.WriteAsync(json);
        }

        private static object Request(int id, string method, object? @params)
            => new { jsonrpc = "2.0", id, method, @params };

        private static object Notify(string method, object? @params)
            => new { jsonrpc = "2.0", method, @params };

        private static async Task<List<JsonElement>> RunLspAsync(params object[] frames)
        {
            using var input = new MemoryStream();
            foreach (var frame in frames)
            {
                await WriteFrame(input, frame);
            }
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
            return messages;
        }

        private static (string[] Labels, bool IsIncomplete) CompletionResult(List<JsonElement> messages, int id)
        {
            var res = messages.Single(m => m.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number && i.GetInt32() == id).GetProperty("result");
            if (res.ValueKind == JsonValueKind.Array)
            {
                return (res.EnumerateArray().Select(item => item.GetProperty("label").GetString()!).ToArray(), false);
            }
            bool incomplete = res.TryGetProperty("isIncomplete", out var inc) && inc.GetBoolean();
            var labels = res.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("label").GetString()!).ToArray();
            return (labels, incomplete);
        }

        [Fact]
        public void VectorCompletionProvidesConciseDefaultSetAndDynamicPrefixExpansion()
        {
            var empty = BuiltinMemberCompletion.TryComplete("float3", "");
            Assert.NotNull(empty);
            Assert.True(empty!.IsIncomplete);
            var emptyLabels = empty.Items.Select(i => i.Label).ToArray();
            Assert.Contains("x", emptyLabels);
            Assert.Contains("y", emptyLabels);
            Assert.Contains("z", emptyLabels);
            Assert.Contains("xy", emptyLabels);
            Assert.Contains("xyz", emptyLabels);
            Assert.Contains("rgb", emptyLabels);
            Assert.DoesNotContain("w", emptyLabels);
            Assert.DoesNotContain("a", emptyLabels);
            Assert.DoesNotContain("xyzw", emptyLabels);

            var prefixZ = BuiltinMemberCompletion.TryComplete("float3", "zy");
            Assert.NotNull(prefixZ);
            Assert.True(prefixZ!.IsIncomplete);
            Assert.Equal(new[] { "zy", "zyx", "zyy", "zyz" }, prefixZ.Items.Select(i => i.Label).ToArray());
            Assert.Equal("float3.zyx -> float3", prefixZ.Items.Single(i => i.Label == "zyx").Detail);

            var full4 = BuiltinMemberCompletion.TryComplete("float3", "zyxz");
            Assert.NotNull(full4);
            Assert.False(full4!.IsIncomplete);
            Assert.Equal(new[] { "zyxz" }, full4.Items.Select(i => i.Label).ToArray());

            // Out-of-range component or mixed alphabets yield empty.
            Assert.Empty(BuiltinMemberCompletion.TryComplete("float3", "w")!.Items);
            Assert.Empty(BuiltinMemberCompletion.TryComplete("float3", "xr")!.Items);

            // Unity aliases and generic syntax.
            Assert.Contains("xyz", BuiltinMemberCompletion.TryComplete("real3", "")!.Items.Select(i => i.Label));
            Assert.Contains("rgba", BuiltinMemberCompletion.TryComplete("fixed4", "")!.Items.Select(i => i.Label));
            Assert.Contains("xyz", BuiltinMemberCompletion.TryComplete("vector<half, 3>", "")!.Items.Select(i => i.Label));

            // Plain scalar remains empty (no spurious completions on float s; s.).
            Assert.Empty(BuiltinMemberCompletion.TryComplete("float", "")!.Items);
        }

        [Fact]
        public void MatrixCompletionSupportsZeroAndOneBasedElementsAndChainedSwizzles()
        {
            var m3x3 = BuiltinMemberCompletion.TryComplete("float3x3", "");
            Assert.NotNull(m3x3);
            Assert.True(m3x3!.IsIncomplete);
            var labels = m3x3.Items.Select(i => i.Label).ToArray();
            Assert.Contains("_m00", labels);
            Assert.Contains("_m22", labels);
            Assert.DoesNotContain("_m30", labels);
            Assert.Contains("_11", labels);
            Assert.Contains("_33", labels);
            Assert.DoesNotContain("_41", labels);

            var filtered = BuiltinMemberCompletion.TryComplete("float4x4", "_m0");
            Assert.Equal(new[] { "_m00", "_m01", "_m02", "_m03" }, filtered!.Items.Select(i => i.Label).ToArray());

            var chained = BuiltinMemberCompletion.TryComplete("real4x4", "_m00_m1");
            Assert.Equal(new[] { "_m00_m10", "_m00_m11", "_m00_m12", "_m00_m13" }, chained!.Items.Select(i => i.Label).ToArray());
            Assert.Equal("real4x4._m00_m11 -> real2", chained.Items.Single(i => i.Label == "_m00_m11").Detail);

            var genericMat = BuiltinMemberCompletion.TryComplete("matrix<float, 2, 3>", "_2");
            Assert.Equal(new[] { "_21", "_22", "_23" }, genericMat!.Items.Select(i => i.Label).ToArray());
        }

        [Fact]
        public void ResourceStreamAndRaytracingBuiltinCompletionWorks()
        {
            var tex2d = BuiltinMemberCompletion.TryComplete("Texture2D<float4>", "")!.Items.Select(i => i.Label).ToArray();
            Assert.Contains("Sample", tex2d);
            Assert.Contains("SampleLevel", tex2d);
            Assert.Contains("Load", tex2d);
            Assert.Contains("Gather", tex2d);
            Assert.Contains("GetDimensions", tex2d);

            var texMs = BuiltinMemberCompletion.TryComplete("Texture2DMS<float4>", "")!.Items.Select(i => i.Label).ToArray();
            Assert.Contains("Load", texMs);
            Assert.Contains("GetSamplePosition", texMs);
            Assert.DoesNotContain("Sample", texMs);

            var rwBuf = BuiltinMemberCompletion.TryComplete("RWStructuredBuffer<MyItem>", "")!.Items.Select(i => i.Label).ToArray();
            Assert.Contains("IncrementCounter", rwBuf);
            Assert.Contains("DecrementCounter", rwBuf);
            Assert.Contains("GetDimensions", rwBuf);

            var rwByte = BuiltinMemberCompletion.TryComplete("RWByteAddressBuffer", "Store")!.Items.Select(i => i.Label).ToArray();
            Assert.Contains("Store", rwByte);
            Assert.Contains("Store4", rwByte);

            var stream = BuiltinMemberCompletion.TryComplete("TriangleStream<Varyings>", "")!.Items.Select(i => i.Label).ToArray();
            Assert.Equal(new[] { "Append", "RestartStrip" }, stream);

            var rayDesc = BuiltinMemberCompletion.TryComplete("RayDesc", "")!.Items.Select(i => i.Label).ToArray();
            Assert.Equal(new[] { "Origin", "TMin", "Direction", "TMax" }, rayDesc);

            var rayQuery = BuiltinMemberCompletion.TryComplete("RayQuery<RAY_FLAG_NONE>", "Proceed")!.Items.Select(i => i.Label).ToArray();
            Assert.Contains("Proceed", rayQuery);
        }

        [Fact]
        public async Task LspCompletionSupportsVectorsMatricesChainedFieldsIndexingUnityTextureMacrosAndCalls()
        {
            string root = Path.Combine(Path.GetTempPath(), "builtin-comp-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string libPath = Path.Combine(root, "Common.hlsl");
                File.WriteAllText(libPath,
                    "struct InputData {\n" +
                    "    float3 positionWS;\n" +
                    "    real4 colorRGBA;\n" +
                    "};\n" +
                    "struct Light { half3 color; half3 direction; };\n" +
                    "Light GetMainLight() { Light l; return l; }\n");

                string mainPath = Path.Combine(root, "Test.hlsl");
                string baseText =
                    "#include \"Common.hlsl\"\n" +
                    "TEXTURE2D(_BaseMap);\n" +
                    "StructuredBuffer<Light> _Lights;\n" +
                    "float4 Shade(InputData inputData, float4x4 m, RayDesc ray)\n" +
                    "{\n" +
                    "    float3 v = inputData.positionWS;\n" +
                    "    MARKER\n" +
                    "    return float4(v, 1);\n" +
                    "}\n";
                File.WriteAllText(mainPath, baseText);
                string uri = new Uri(mainPath).AbsoluteUri;

                string tVec = baseText.Replace("MARKER", "v.", StringComparison.Ordinal);
                string tVecPrefix = baseText.Replace("MARKER", "v.zy", StringComparison.Ordinal);
                string tChained = baseText.Replace("MARKER", "inputData.positionWS.", StringComparison.Ordinal);
                string tMat = baseText.Replace("MARKER", "m._m0", StringComparison.Ordinal);
                string tMatRow = baseText.Replace("MARKER", "m[0].", StringComparison.Ordinal);
                string tTex = baseText.Replace("MARKER", "_BaseMap.", StringComparison.Ordinal);
                string tBufIdx = baseText.Replace("MARKER", "_Lights[0].", StringComparison.Ordinal);
                string tCallChain = baseText.Replace("MARKER", "GetMainLight().color.", StringComparison.Ordinal);
                string tRayOrigin = baseText.Replace("MARKER", "ray.Origin.", StringComparison.Ordinal);

                var messages = await RunLspAsync(
                    Request(1, "initialize", new { initializationOptions = new { includes = new { projectRoot = root } } }),
                    Notify("initialized", new { }),
                    Notify("textDocument/didOpen", new { textDocument = new { uri, languageId = "hlsl", version = 1, text = tVec } }),
                    Request(2, "textDocument/completion", new { textDocument = new { uri }, position = new { line = 6, character = 6 } }),
                    Notify("textDocument/didChange", new { textDocument = new { uri, version = 2 }, contentChanges = new[] { new { text = tVecPrefix } } }),
                    Request(3, "textDocument/completion", new { textDocument = new { uri }, position = new { line = 6, character = 8 } }),
                    Notify("textDocument/didChange", new { textDocument = new { uri, version = 3 }, contentChanges = new[] { new { text = tChained } } }),
                    Request(4, "textDocument/completion", new { textDocument = new { uri }, position = new { line = 6, character = 25 } }),
                    Notify("textDocument/didChange", new { textDocument = new { uri, version = 4 }, contentChanges = new[] { new { text = tMat } } }),
                    Request(5, "textDocument/completion", new { textDocument = new { uri }, position = new { line = 6, character = 9 } }),
                    Notify("textDocument/didChange", new { textDocument = new { uri, version = 5 }, contentChanges = new[] { new { text = tMatRow } } }),
                    Request(6, "textDocument/completion", new { textDocument = new { uri }, position = new { line = 6, character = 9 } }),
                    Notify("textDocument/didChange", new { textDocument = new { uri, version = 6 }, contentChanges = new[] { new { text = tTex } } }),
                    Request(7, "textDocument/completion", new { textDocument = new { uri }, position = new { line = 6, character = 13 } }),
                    Notify("textDocument/didChange", new { textDocument = new { uri, version = 7 }, contentChanges = new[] { new { text = tBufIdx } } }),
                    Request(8, "textDocument/completion", new { textDocument = new { uri }, position = new { line = 6, character = 15 } }),
                    Notify("textDocument/didChange", new { textDocument = new { uri, version = 8 }, contentChanges = new[] { new { text = tCallChain } } }),
                    Request(9, "textDocument/completion", new { textDocument = new { uri }, position = new { line = 6, character = 25 } }),
                    Notify("textDocument/didChange", new { textDocument = new { uri, version = 9 }, contentChanges = new[] { new { text = tRayOrigin } } }),
                    Request(10, "textDocument/completion", new { textDocument = new { uri }, position = new { line = 6, character = 15 } }),
                    Request(11, "shutdown", null),
                    Notify("exit", new { }));

                var rVec = CompletionResult(messages, 2);
                Assert.True(rVec.IsIncomplete);
                Assert.Contains("xyz", rVec.Labels);
                Assert.DoesNotContain("w", rVec.Labels);

                var rVecPrefix = CompletionResult(messages, 3);
                Assert.Contains("zyx", rVecPrefix.Labels);

                var rChained = CompletionResult(messages, 4);
                Assert.Contains("xyz", rChained.Labels);
                Assert.DoesNotContain("w", rChained.Labels);

                var rMat = CompletionResult(messages, 5);
                Assert.Equal(new[] { "_m00", "_m01", "_m02", "_m03" }, rMat.Labels);

                var rMatRow = CompletionResult(messages, 6);
                Assert.Contains("xyzw", rMatRow.Labels);

                var rTex = CompletionResult(messages, 7);
                Assert.Contains("Sample", rTex.Labels);
                Assert.Contains("SampleLevel", rTex.Labels);
                Assert.Contains("GetDimensions", rTex.Labels);

                var rBufIdx = CompletionResult(messages, 8);
                Assert.Contains("color", rBufIdx.Labels);
                Assert.Contains("direction", rBufIdx.Labels);

                var rCallChain = CompletionResult(messages, 9);
                Assert.Contains("rgb", rCallChain.Labels);
                Assert.DoesNotContain("w", rCallChain.Labels);

                var rRayOrigin = CompletionResult(messages, 10);
                Assert.Contains("xyz", rRayOrigin.Labels);
            }
            finally
            {
                if (Directory.Exists(root)) { Directory.Delete(root, true); }
            }
        }

        [Fact]
        public void PhysicalDeclarationNavigationSupportsMatrixElementsAndUnityVectorAliases()
        {
            string root = Path.Combine(Path.GetTempPath(), "mat-nav-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string path = Path.Combine(root, "MatNav.hlsl");
                string text =
                    "float4x4 gMat;\n" +
                    "real3 gPos;\n" +
                    "float3 Test(float4x4 localMat)\n" +
                    "{\n" +
                    "    float a = localMat._m03;\n" +
                    "    float3 b = gMat._m00_m11_m22;\n" +
                    "    float2 c = gMat._11_22;\n" +
                    "    real3 d = gPos.xyz;\n" +
                    "    return b + d + a + c.x;\n" +
                    "}\n";
                File.WriteAllText(path, text);
                var store = new DocumentStore();
                string uri = new Uri(path).AbsoluteUri;
                store.Open(uri, "hlsl", text, 1);
                var analysis = new DocumentAnalysis(store.Get(uri)!);
                var provider = new WorkspaceFileProvider(store);
                var config = new IncludeConfiguration(root);

                var localRes = ExploratoryDefinition.Query(analysis, text.IndexOf("_m03", StringComparison.Ordinal) + 1, provider, config, CancellationToken.None);
                Assert.Single(localRes.Locations);
                Assert.Equal("float4x4._m03 -> float", Assert.Single(localRes.Status.PhysicalSwizzles));

                var globalMRes = ExploratoryDefinition.Query(analysis, text.IndexOf("_m00_m11_m22", StringComparison.Ordinal) + 2, provider, config, CancellationToken.None);
                Assert.Single(globalMRes.Locations);
                Assert.Equal("float4x4._m00_m11_m22 -> float3", Assert.Single(globalMRes.Status.PhysicalSwizzles));

                var oneBasedRes = ExploratoryDefinition.Query(analysis, text.IndexOf("_11_22", StringComparison.Ordinal) + 1, provider, config, CancellationToken.None);
                Assert.Single(oneBasedRes.Locations);
                Assert.Equal("float4x4._11_22 -> float2", Assert.Single(oneBasedRes.Status.PhysicalSwizzles));

                var realRes = ExploratoryDefinition.Query(analysis, text.IndexOf(".xyz", StringComparison.Ordinal) + 2, provider, config, CancellationToken.None);
                Assert.Single(realRes.Locations);
                Assert.Equal("real3.xyz -> real3", Assert.Single(realRes.Status.PhysicalSwizzles));
            }
            finally
            {
                if (Directory.Exists(root)) { Directory.Delete(root, true); }
            }
        }

        [Fact]
        public void SemanticTokensHighlightCrossFileCallsExternalTypesMembersUnityMacrosAndNumericTypes()
        {
            string hlsl =
                "TEXTURE2D(_BaseMap);\n" +
                "SAMPLER(sampler_BaseMap);\n" +
                "float4 _BaseColor;\n" +
                "static float gMutable;\n" +
                "real4 Frag(InputData inputData, float4x4 m) : SV_Target\n" +
                "{\n" +
                "    const float kGain = 2.0;\n" +
                "    float3 worldPos = TransformObjectToWorld(inputData.positionWS.xyz);\n" +
                "    real4 tex = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, inputData.uv);\n" +
                "    float4 direct = _BaseMap.Sample(sampler_BaseMap, inputData.uv);\n" +
                "    float s = saturate(m._m03 * _Time.x * kGain + gMutable);\n" +
                "    return tex * _BaseColor + direct + float4(worldPos, s);\n" +
                "}\n";

            var store = new DocumentStore();
            string uri = "file:///semantic-test.hlsl";
            store.Open(uri, "hlsl", hlsl, 1);
            var analysis = new DocumentAnalysis(store.Get(uri)!);
            var sem = SemanticTokensProvider.Build(analysis, CancellationToken.None);

            // Decode relative semantic tokens into (text, tokenType, modifiers)
            var lines = hlsl.Split('\n');
            var decoded = new List<(string Text, string Type, int Mods)>();
            int line = 0, ch = 0;
            for (int i = 0; i < sem.Data.Count; i += 5)
            {
                int dLine = sem.Data[i];
                int dStart = sem.Data[i + 1];
                int len = sem.Data[i + 2];
                int typeIdx = sem.Data[i + 3];
                int mods = sem.Data[i + 4];
                if (dLine > 0) { line += dLine; ch = dStart; }
                else { ch += dStart; }
                decoded.Add((lines[line].Substring(ch, len), SemanticTokensProvider.TokenTypes[typeIdx], mods));
            }

            const int ModDeclaration = 1;
            const int ModReadonly = 2;
            const int ModDefaultLibrary = 8;

            Assert.Contains(("TEXTURE2D", "macro", ModDefaultLibrary), decoded);
            Assert.Contains(("SAMPLER", "macro", ModDefaultLibrary), decoded);
            Assert.Contains(("SAMPLE_TEXTURE2D", "macro", ModDefaultLibrary), decoded);
            Assert.Contains(("real4", "type", ModDefaultLibrary), decoded);
            Assert.Contains(("float3", "type", ModDefaultLibrary), decoded);
            Assert.Contains(("float4x4", "type", ModDefaultLibrary), decoded);
            Assert.Contains(("float", "type", ModDefaultLibrary), decoded);
            Assert.Contains(("InputData", "struct", 0), decoded);
            Assert.Contains(("SV_Target", "modifier", 0), decoded);
            Assert.Contains(("TransformObjectToWorld", "function", 0), decoded);
            Assert.Contains(("saturate", "function", ModDefaultLibrary), decoded);
            Assert.Contains(("Sample", "function", 0), decoded);
            Assert.Contains(("positionWS", "property", 0), decoded);
            Assert.Contains(("xyz", "property", 0), decoded);
            Assert.Contains(("_m03", "property", 0), decoded);

            // Uniform / const / built-in Unity globals carry readonly; static mutable globals and ordinary locals do not.
            Assert.Contains(("_BaseColor", "variable", ModDeclaration | ModReadonly), decoded);
            Assert.Contains(("_BaseColor", "variable", ModReadonly), decoded);
            Assert.Contains(("kGain", "variable", ModDeclaration | ModReadonly), decoded);
            Assert.Contains(("kGain", "variable", ModReadonly), decoded);
            Assert.Contains(("_Time", "variable", ModReadonly | ModDefaultLibrary), decoded);
            Assert.Contains(("gMutable", "variable", ModDeclaration), decoded);
            Assert.Contains(("gMutable", "variable", 0), decoded);
            Assert.Contains(("worldPos", "variable", ModDeclaration), decoded);
            Assert.Contains(("worldPos", "variable", 0), decoded);
        }
    }
}
