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
using ShaderLab.Workspaces;
using ShaderLab.LanguageServer.Protocol;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class InteractiveCompletionAndRenameTests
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

        private static string[] CompletionLabels(List<JsonElement> messages, int id)
        {
            var res = messages.Single(m => m.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number && i.GetInt32() == id).GetProperty("result");
            var arr = res.ValueKind == JsonValueKind.Array ? res : res.GetProperty("items");
            return arr.EnumerateArray().Select(item => item.GetProperty("label").GetString()!).ToArray();
        }

        [Fact]
        public async Task MidTypingCompletionReturnsIncludedFunctionsStructFieldsIntrinsicsAndKeywordsWithoutSemicolon()
        {
            string root = Path.Combine(Path.GetTempPath(), "interactive-comp-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string libPath = Path.Combine(root, "UrpLike.hlsl");
                File.WriteAllText(libPath,
                    "struct InputData {\n" +
                    "    float3 positionWS;\n" +
                    "    half3 normalWS;\n" +
                    "    half3 bakedGI;\n" +
                    "};\n" +
                    "struct Light { half3 direction; half3 color; };\n" +
                    "Light GetMainLight() { Light l; return l; }\n");

                string mainPath = Path.Combine(root, "CustomLighting.hlsl");
                string baseText =
                    "#include \"UrpLike.hlsl\"\n" +
                    "#include \"NonExistentOptional.hlsl\"\n" +
                    "half3 Shade(InputData inputData)\n" +
                    "{\n" +
                    "    half3 albedo = inputData.normalWS;\n" +
                    "    MARKER\n" +
                    "    return albedo;\n" +
                    "}\n";
                File.WriteAllText(mainPath, baseText);
                string uri = new Uri(mainPath).AbsoluteUri;

                string textGetM = baseText.Replace("MARKER", "GetM", StringComparison.Ordinal);
                string textDot = baseText.Replace("MARKER", "inputData.", StringComparison.Ordinal);
                string textSat = baseText.Replace("MARKER", "sat", StringComparison.Ordinal);
                string textHalf = baseText.Replace("MARKER", "half", StringComparison.Ordinal);
                string textComment = baseText.Replace("MARKER", "// GetM", StringComparison.Ordinal);
                string textScalarDot = baseText.Replace("MARKER", "float s = 1; s.", StringComparison.Ordinal);

                var messages = await RunLspAsync(
                    Request(1, "initialize", new { initializationOptions = new { includes = new { projectRoot = root } } }),
                    Notify("initialized", new { }),
                    Notify("textDocument/didOpen", new { textDocument = new { uri, languageId = "hlsl", version = 1, text = textGetM } }),
                    Request(2, "textDocument/completion", new { textDocument = new { uri }, position = new { line = 5, character = 8 } }),
                    Notify("textDocument/didChange", new { textDocument = new { uri, version = 2 }, contentChanges = new[] { new { text = textDot } } }),
                    Request(3, "textDocument/completion", new { textDocument = new { uri }, position = new { line = 5, character = 14 } }),
                    Notify("textDocument/didChange", new { textDocument = new { uri, version = 3 }, contentChanges = new[] { new { text = textSat } } }),
                    Request(4, "textDocument/completion", new { textDocument = new { uri }, position = new { line = 5, character = 7 } }),
                    Notify("textDocument/didChange", new { textDocument = new { uri, version = 4 }, contentChanges = new[] { new { text = textHalf } } }),
                    Request(5, "textDocument/completion", new { textDocument = new { uri }, position = new { line = 5, character = 8 } }),
                    Notify("textDocument/didChange", new { textDocument = new { uri, version = 5 }, contentChanges = new[] { new { text = textComment } } }),
                    Request(6, "textDocument/completion", new { textDocument = new { uri }, position = new { line = 5, character = 11 } }),
                    Notify("textDocument/didChange", new { textDocument = new { uri, version = 6 }, contentChanges = new[] { new { text = textScalarDot } } }),
                    Request(7, "textDocument/completion", new { textDocument = new { uri }, position = new { line = 5, character = 19 } }),
                    Request(8, "shutdown", null),
                    Notify("exit", new { }));

                Assert.Contains("GetMainLight", CompletionLabels(messages, 2));
                var dotLabels = CompletionLabels(messages, 3);
                Assert.Contains("positionWS", dotLabels);
                Assert.Contains("normalWS", dotLabels);
                Assert.Contains("bakedGI", dotLabels);
                Assert.Contains("saturate", CompletionLabels(messages, 4));
                var halfLabels = CompletionLabels(messages, 5);
                Assert.Contains("half", halfLabels);
                Assert.Contains("half3", halfLabels);
                Assert.DoesNotContain("albedo", halfLabels);
                Assert.Empty(CompletionLabels(messages, 6));
                Assert.Empty(CompletionLabels(messages, 7));
            }
            finally
            {
                if (Directory.Exists(root)) { Directory.Delete(root, true); }
            }
        }

        [Fact]
        public void LocalRenameSupportsInFunctionConditionalsOverloadsFieldNameShadowingAndOutsideUnityMacros()
        {
            string hlsl =
                "#ifndef TEST_LIGHTING_INCLUDED\n" +
                "#define TEST_LIGHTING_INCLUDED\n" +
                "#include \"Core.hlsl\"\n" +
                "struct Attributes {\n" +
                "    float4 positionOS : POSITION;\n" +
                "    UNITY_VERTEX_INPUT_INSTANCE_ID\n" +
                "};\n" +
                "Light GetMainLight() { Light l; return l; }\n" +
                "Light GetMainLight(float4 sc) { Light l = GetMainLight(); return l; }\n" +
                "half3 Shade(InputData inputData)\n" +
                "{\n" +
                "#ifdef _SPECULARHIGHLIGHTS_OFF\n" +
                "    bool specOff = true;\n" +
                "#else\n" +
                "    bool specOff = false;\n" +
                "#endif\n" +
                "    Light mainLight = GetMainLight();\n" +
                "    half3 color = mainLight.color;\n" +
                "#if defined(_SCREEN_SPACE_OCCLUSION)\n" +
                "    color *= inputData.occlusion;\n" +
                "#endif\n" +
                "    return specOff ? color : saturate(color);\n" +
                "}\n" +
                "#endif\n";

            var store = new DocumentStore();
            string uri = "file:///test-lighting.hlsl";
            store.Open(uri, "hlsl", hlsl, 1);
            var analysis = new DocumentAnalysis(store.Get(uri)!);

            // Unique local variable inside a function with #ifdef/#if, overloaded GetMainLight(),
            // unrelated multi-branch specOff, outside-function UNITY_VERTEX_INPUT_INSTANCE_ID, and mainLight.color.
            int colorOffset = hlsl.IndexOf("half3 color =", StringComparison.Ordinal) + "half3 ".Length;
            var colorProof = LocalRenameProvider.Prepare(analysis, colorOffset, CancellationToken.None);
            Assert.NotNull(colorProof);
            Assert.Equal(4, colorProof!.Spans.Count); // declaration + color *= + 2 return uses (NOT mainLight.color!)
            Assert.True(LocalRenameProvider.CanRename(colorProof, "shadedColor", CancellationToken.None));
            Assert.False(LocalRenameProvider.CanRename(colorProof, "_SCREEN_SPACE_OCCLUSION", CancellationToken.None));

            // Multi-branch duplicate declaration (specOff declared in both #ifdef and #else) stays safely rejected.
            int specOffset = hlsl.IndexOf("bool specOff = true", StringComparison.Ordinal) + "bool ".Length;
            Assert.Null(LocalRenameProvider.Prepare(analysis, specOffset, CancellationToken.None));

            // Function wrapped inside non-header-guard #if stays safely rejected.
            string wrapped = "#if FEATURE\nfloat f(float value){ return value; }\n#endif\n";
            store.Open("file:///wrapped.hlsl", "hlsl", wrapped, 1);
            Assert.Null(LocalRenameProvider.Prepare(new DocumentAnalysis(store.Get("file:///wrapped.hlsl")!), wrapped.IndexOf("value", StringComparison.Ordinal), CancellationToken.None));

            // In-function #if condition mentioning target variable stays safely rejected.
            string condCollision = "#include \"Core.hlsl\"\nfloat f(float value){\n#if value\nreturn value;\n#endif\nreturn value;\n}\n";
            store.Open("file:///cond-collision.hlsl", "hlsl", condCollision, 1);
            Assert.Null(LocalRenameProvider.Prepare(new DocumentAnalysis(store.Get("file:///cond-collision.hlsl")!), condCollision.IndexOf("value", StringComparison.Ordinal), CancellationToken.None));
        }

        [Fact]
        public async Task LargeMultiIncludeDocumentServesFastPathCompletionBeforeDeferredDiagnostics()
        {
            string root = Path.Combine(Path.GetTempPath(), "fast-comp-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                for (int i = 0; i < 4; i++)
                {
                    File.WriteAllText(Path.Combine(root, $"dep{i}.hlsl"),
                        $"struct Data{i} {{ float3 field{i}; half3 normal{i}; }};\n" +
                        $"float HelperFunc{i}(float x) {{ return x + {i}.0; }}\n");
                }
                string mainPath = Path.Combine(root, "LargeMain.hlsl");
                string padding = new string(' ', 0) + string.Concat(Enumerable.Repeat("// padding line for large shader document\n", 220));
                string baseText =
                    "#include \"dep0.hlsl\"\n#include \"dep1.hlsl\"\n#include \"dep2.hlsl\"\n#include \"dep3.hlsl\"\n" +
                    padding +
                    "float3 Entry(Data2 d) {\n" +
                    "    MARKER\n" +
                    "    return d.field2;\n" +
                    "}\n";
                File.WriteAllText(mainPath, baseText);
                string uri = new Uri(mainPath).AbsoluteUri;
                int markerLine = baseText.Split('\n').TakeWhile(l => !l.Contains("MARKER", StringComparison.Ordinal)).Count();

                string edit1 = baseText.Replace("MARKER", "Help", StringComparison.Ordinal);
                string edit2 = baseText.Replace("MARKER", "d.", StringComparison.Ordinal);
                string edit3 = baseText.Replace("MARKER", "float3 ok = d.normal2;", StringComparison.Ordinal);

                var messages = await RunLspAsync(
                    Request(1, "initialize", new { initializationOptions = new { includes = new { projectRoot = root } } }),
                    Notify("initialized", new { }),
                    Notify("textDocument/didOpen", new { textDocument = new { uri, languageId = "hlsl", version = 1, text = baseText.Replace("MARKER", "", StringComparison.Ordinal) } }),
                    Request(10, "textDocument/documentSymbol", new { textDocument = new { uri } }),
                    Request(11, "textDocument/documentLink", new { textDocument = new { uri } }),
                    Request(12, "textDocument/foldingRange", new { textDocument = new { uri } }),
                    Request(13, "textDocument/semanticTokens/full", new { textDocument = new { uri } }),
                    Request(14, "textDocument/prepareRename", new { textDocument = new { uri }, position = new { line = markerLine - 1, character = "float3 Entry(Data2 ".Length } }),
                    Notify("textDocument/didChange", new { textDocument = new { uri, version = 2 }, contentChanges = new[] { new { text = edit1 } } }),
                    Request(2, "textDocument/completion", new { textDocument = new { uri }, position = new { line = markerLine, character = 8 } }),
                    Notify("textDocument/didChange", new { textDocument = new { uri, version = 3 }, contentChanges = new[] { new { text = edit2 } } }),
                    Request(3, "textDocument/completion", new { textDocument = new { uri }, position = new { line = markerLine, character = 6 } }),
                    Notify("textDocument/didChange", new { textDocument = new { uri, version = 4 }, contentChanges = new[] { new { text = edit3 } } }),
                    Request(4, "shutdown", null),
                    Notify("exit", new { }));

                Assert.NotEmpty(messages.Single(m => m.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number && i.GetInt32() == 10).GetProperty("result").EnumerateArray());
                Assert.Equal(4, messages.Single(m => m.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number && i.GetInt32() == 11).GetProperty("result").GetArrayLength());
                Assert.NotEmpty(messages.Single(m => m.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number && i.GetInt32() == 12).GetProperty("result").EnumerateArray());
                Assert.NotEmpty(messages.Single(m => m.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number && i.GetInt32() == 13).GetProperty("result").GetProperty("data").EnumerateArray());
                Assert.Equal("d", messages.Single(m => m.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number && i.GetInt32() == 14).GetProperty("result").GetProperty("placeholder").GetString());

                Assert.Contains("HelperFunc3", CompletionLabels(messages, 2));
                var memberLabels = CompletionLabels(messages, 3);
                Assert.Contains("field2", memberLabels);
                Assert.Contains("normal2", memberLabels);

                // Both didOpen (v1) and intermediate didChange (v2, v3) defer heavy diagnostics so
                // single-file UI features and fast-path completion are never blocked on file open or typing.
                var diagVersions = messages
                    .Where(m => m.TryGetProperty("method", out var method) && method.GetString() == "textDocument/publishDiagnostics")
                    .Select(m => m.GetProperty("params").GetProperty("version").GetInt32())
                    .ToArray();
                Assert.DoesNotContain(1, diagVersions);
                Assert.DoesNotContain(2, diagVersions);
                Assert.DoesNotContain(3, diagVersions);
            }
            finally
            {
                if (Directory.Exists(root)) { Directory.Delete(root, true); }
            }
        }

        [Fact]
        public void MultiPassShaderReusesUnchangedPassRoutedEntriesAcrossEdits()
        {
            string root = Path.Combine(Path.GetTempPath(), "pass-reuse-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                File.WriteAllText(Path.Combine(root, "common.hlsl"), "float sharedFn(float x) { return x * 2.0; }\n");
                string shaderPath = Path.Combine(root, "MultiPass.shader");
                string v1 =
                    "Shader \"Test/MultiPass\" {\n" +
                    "    SubShader {\n" +
                    "        Pass {\n" +
                    "            HLSLPROGRAM\n" +
                    "            #include \"common.hlsl\"\n" +
                    "            float p1(float a) { return sharedFn(a); }\n" +
                    "            ENDHLSL\n" +
                    "        }\n" +
                    "        Pass {\n" +
                    "            HLSLPROGRAM\n" +
                    "            #include \"common.hlsl\"\n" +
                    "            float p2(float b) { return sharedFn(b); }\n" +
                    "            ENDHLSL\n" +
                    "        }\n" +
                    "    }\n" +
                    "}\n";
                string v2 = v1.Replace("return sharedFn(b);", "return sharedFn(b) + 1.0;", StringComparison.Ordinal);
                File.WriteAllText(shaderPath, v1);

                var store = new DocumentStore();
                string uri = new Uri(shaderPath).AbsoluteUri;
                var config = new IncludeConfiguration(root);
                var files = new WorkspaceFileProvider(store);

                store.Open(uri, "shaderlab", v1, 1);
                var a1 = new DocumentAnalysis(store.Get(uri)!);
                var c1 = EntryDependencies.Capture(a1, files, config, CancellationToken.None);
                Assert.Equal(2, a1.RoutedEntries.Count);

                store.Change(uri, 2, new[] { new DocumentChange(v2) });
                var a2 = new DocumentAnalysis(store.Get(uri)!);
                var c2 = EntryDependencies.Capture(a2, files, config, CancellationToken.None, c1);
                Assert.Equal(2, a2.RoutedEntries.Count);

                // Pass 1 is unchanged -> exact same RoutedHlslEntry instance is reused without re-preprocessing.
                Assert.Same(a1.RoutedEntries[0], a2.RoutedEntries[0]);
                // Pass 2 changed -> fresh RoutedHlslEntry is built.
                Assert.NotSame(a1.RoutedEntries[1], a2.RoutedEntries[1]);
                Assert.NotNull(c2.Snapshot);
            }
            finally
            {
                if (Directory.Exists(root)) { Directory.Delete(root, true); }
            }
        }
    }
}
