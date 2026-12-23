using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShaderLab.LanguageServer;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class DegradedUnityEnvironmentUnitTests
    {
        [Fact]
        public void ParseEnvironmentEditorPathsFiltersRelativeAndRespectsLimit()
        {
            string absA = Path.Combine(Path.GetTempPath(), "unity-a", "Editor", "Unity.exe");
            string absB = Path.Combine(Path.GetTempPath(), "unity-b", "Editor", "Unity.exe");
            string raw = "\"" + absA + "\"" + Path.PathSeparator + "relative/path" + Path.PathSeparator + absB;
            var parsed = UnityEnvironment.ParseEnvironmentEditorPaths(raw);
            Assert.Equal(2, parsed.Count);
            Assert.Equal(WorkspaceFileProvider.Normalize(absA), parsed[0]);
            Assert.Equal(WorkspaceFileProvider.Normalize(absB), parsed[1]);
            Assert.Empty(UnityEnvironment.ParseEnvironmentEditorPaths("   "));
        }

        [Fact]
        public void ParseHubSecondaryInstallRootAndEditorsJsonHandleValidAndInvalidInputs()
        {
            string absHub = Path.Combine(Path.GetTempPath(), "CustomHubEditors");
            string secondaryJson = JsonSerializer.Serialize(absHub);
            Assert.Equal(WorkspaceFileProvider.Normalize(absHub), UnityEnvironment.ParseHubSecondaryInstallRoot(secondaryJson));
            Assert.Null(UnityEnvironment.ParseHubSecondaryInstallRoot("\"relative/editors\""));
            Assert.Null(UnityEnvironment.ParseHubSecondaryInstallRoot("{not-json"));

            string absMatch = Path.Combine(absHub, "2022.3.17f1", "Editor", "Unity.exe");
            string absOther = Path.Combine(absHub, "2021.3.1f1", "Editor", "Unity.exe");
            string editorsJson = JsonSerializer.Serialize(new
            {
                editors = new { version = "2021.3.1f1", location = new[] { absOther } },
                v2022 = new { version = "2022.3.17f1", location = new[] { absMatch, "relative/ignored" } }
            });
            var matched = UnityEnvironment.ParseHubEditorsJson(editorsJson, "2022.3.17f1");
            Assert.Equal(new[] { WorkspaceFileProvider.Normalize(absMatch), WorkspaceFileProvider.Normalize(absOther) }, matched);
            // Recorded versions can be stale, so other entries stay candidates for executable verification.
            Assert.Equal(2, UnityEnvironment.ParseHubEditorsJson(editorsJson, "2020.3.13f1").Count);
            Assert.Empty(UnityEnvironment.ParseHubEditorsJson("not-json", "2022.3.17f1"));
        }

        [Fact]
        public void HubEditorsProbeReadsBothFormatsWithMatchingVersionFirst()
        {
            string hub = Path.Combine(Path.GetTempPath(), "shaderlab-hub-" + Guid.NewGuid().ToString("N"));
            string legacy = Path.Combine(hub, "legacy", "Unity.exe");
            string replaced = Path.Combine(hub, "replaced", "Unity.exe");
            string exact = Path.Combine(hub, "exact", "Unity.exe");
            Directory.CreateDirectory(hub);
            try
            {
                Assert.Empty(UnityEnvironment.ProbeHubEditorsJsonPaths(hub, "2020.3.13f1"));

                File.WriteAllText(Path.Combine(hub, "editors.json"),
                    JsonSerializer.Serialize(new { old = new { version = "2020.3.1f1", location = new[] { legacy, replaced } } }));
                File.WriteAllText(Path.Combine(hub, "editors-v2.json"), JsonSerializer.Serialize(new
                {
                    schema_version = "2",
                    data = new object[]
                    {
                        new { version = "2020.3.2f1", location = new[] { replaced } },
                        new { version = "2020.3.13f1", location = new[] { exact } },
                        new { version = "2020.3.13f1" },
                        "malformed"
                    }
                }));
                Assert.Equal(new[] { exact, replaced, legacy }.Select(path => WorkspaceFileProvider.Normalize(path)),
                    UnityEnvironment.ProbeHubEditorsJsonPaths(hub, "2020.3.13f1"));

                // A damaged file must not hide the other one.
                File.WriteAllText(Path.Combine(hub, "editors-v2.json"), "{");
                Assert.Equal(2, UnityEnvironment.ProbeHubEditorsJsonPaths(hub, "2020.3.13f1").Count);
            }
            finally { Directory.Delete(hub, true); }
        }

        [Fact]
        public void IsLikelyUnityBuiltinIncludeDistinguishesEngineHeadersFromProjectHeaders()
        {
            Assert.True(LspServer.IsLikelyUnityBuiltinInclude("\"UnityCG.cginc\""));
            Assert.True(LspServer.IsLikelyUnityBuiltinInclude("<HLSLSupport.cginc>"));
            Assert.True(LspServer.IsLikelyUnityBuiltinInclude("\"Lighting.cginc\""));
            Assert.True(LspServer.IsLikelyUnityBuiltinInclude("\"UnityCG.glslinc\""));
            Assert.False(LspServer.IsLikelyUnityBuiltinInclude("\"Assets/Shaders/MyHelper.cginc\""));
            Assert.False(LspServer.IsLikelyUnityBuiltinInclude("\"Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl\""));
            Assert.False(LspServer.IsLikelyUnityBuiltinInclude("\"LocalHelper.hlsl\""));
            Assert.False(LspServer.IsLikelyUnityBuiltinInclude(""));
        }
    }

    public sealed partial class LspServerTests
    {
        [Fact]
        public async Task MissingUnityIncludesDegradesGracefullyWithPhysicalSignatureHelpAndSingleInfoNotice()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-degraded-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "Assets"));
            Directory.CreateDirectory(Path.Combine(root, "Packages"));
            Directory.CreateDirectory(Path.Combine(root, "ProjectSettings"));
            File.WriteAllText(Path.Combine(root, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 2099.9.9f1\n");

            string helperPath = Path.Combine(root, "Assets", "CustomLighting.hlsl");
            File.WriteAllText(helperPath, "float4 ComputeCustomLight(float3 normalWS, float roughness)\n{\n    return float4(normalWS, roughness);\n}\n");

            string shaderText =
                "Shader \"Test/Degraded\"\n" +
                "{\n" +
                "    SubShader\n" +
                "    {\n" +
                "        Pass\n" +
                "        {\n" +
                "            CGPROGRAM\n" +
                "            #include \"UnityCG.cginc\"\n" +
                "            #include \"CustomLighting.hlsl\"\n" +
                "            float4 LocalHelper(float a, float b)\n" +
                "            {\n" +
                "                return float4(a, b, 0, 1);\n" +
                "            }\n" +
                "            float4 frag(float3 n) : SV_Target\n" +
                "            {\n" +
                "                float4 c1 = ComputeCustomLight(n, 0.5);\n" +
                "                float4 c2 = LocalHelper(1.0, 2.0);\n" +
                "                float v = lerp(0.0, 1.0, 0.5);\n" +
                "                return c1 + c2 + v;\n" +
                "            }\n" +
                "            ENDCG\n" +
                "        }\n" +
                "    }\n" +
                "}\n";

            string shaderPath1 = Path.Combine(root, "Assets", "Degraded1.shader");
            string shaderPath2 = Path.Combine(root, "Assets", "Degraded2.shader");
            File.WriteAllText(shaderPath1, shaderText);
            File.WriteAllText(shaderPath2, shaderText);
            string uri1 = new Uri(shaderPath1).AbsoluteUri;
            string uri2 = new Uri(shaderPath2).AbsoluteUri;

            // Line numbers (0-based):
            // 9:  "            float4 LocalHelper(float a, float b)"
            // 15: "                float4 c1 = ComputeCustomLight(n, 0.5);"
            // 16: "                float4 c2 = LocalHelper(1.0, 2.0);"
            // 17: "                float v = lerp(0.0, 1.0, 0.5);"
            int colIncludedArg2 = "                float4 c1 = ComputeCustomLight(n, ".Length;
            int colLocalArg2 = "                float4 c2 = LocalHelper(1.0, ".Length;
            int colIntrinsicArg3 = "                float v = lerp(0.0, 1.0, ".Length;
            int colHeaderParam = "            float4 LocalHelper(float a, ".Length;
            int colCustomLightCall = "                float4 c1 = ".Length + 2;

            try
            {
                var session = await Run(
                    Request(1, "initialize", JsonSerializer.Serialize(new { rootUri = new Uri(root).AbsoluteUri })),
                    Notify("initialized", "{}"),
                    Open(uri1, shaderText, 1),
                    Open(uri2, shaderText, 1),
                    Request(2, "textDocument/signatureHelp", JsonSerializer.Serialize(new { textDocument = new { uri = uri1 }, position = new { line = 15, character = colIncludedArg2 } })),
                    Request(3, "textDocument/signatureHelp", JsonSerializer.Serialize(new { textDocument = new { uri = uri1 }, position = new { line = 16, character = colLocalArg2 } })),
                    Request(4, "textDocument/signatureHelp", JsonSerializer.Serialize(new { textDocument = new { uri = uri1 }, position = new { line = 17, character = colIntrinsicArg3 } })),
                    Request(5, "textDocument/signatureHelp", JsonSerializer.Serialize(new { textDocument = new { uri = uri1 }, position = new { line = 9, character = colHeaderParam } })),
                    Request(6, "textDocument/definition", JsonSerializer.Serialize(new { textDocument = new { uri = uri1 }, position = new { line = 15, character = colCustomLightCall } })));

                JsonElement Result(int id) => session.Messages.Single(m => m.TryGetProperty("id", out var v) && v.GetInt32() == id).GetProperty("result");

                // P1: Included custom function signature works despite missing UnityCG.cginc
                JsonElement sigIncluded = Result(2);
                Assert.Equal(JsonValueKind.Object, sigIncluded.ValueKind);
                Assert.Equal(1, sigIncluded.GetProperty("activeParameter").GetInt32());
                var includedItem = Assert.Single(sigIncluded.GetProperty("signatures").EnumerateArray());
                Assert.Contains("ComputeCustomLight", includedItem.GetProperty("label").GetString());
                Assert.Equal(2, includedItem.GetProperty("parameters").GetArrayLength());
                Assert.Contains("Potential physical signature fallback", includedItem.GetProperty("documentation").GetString());

                // P1: Same-document function signature works
                JsonElement sigLocal = Result(3);
                Assert.Equal(1, sigLocal.GetProperty("activeParameter").GetInt32());
                var localItem = Assert.Single(sigLocal.GetProperty("signatures").EnumerateArray());
                Assert.Contains("LocalHelper", localItem.GetProperty("label").GetString());

                // P1: HLSL intrinsic fallback signature works
                JsonElement sigIntrinsic = Result(4);
                Assert.Equal(2, sigIntrinsic.GetProperty("activeParameter").GetInt32());
                var intrinsicItem = Assert.Single(sigIntrinsic.GetProperty("signatures").EnumerateArray());
                Assert.Contains("lerp", intrinsicItem.GetProperty("label").GetString());

                // P1 negative: Function declaration header parameter list must NOT trigger call signature help
                Assert.Equal(JsonValueKind.Null, Result(5).ValueKind);

                // Definition to Assets/CustomLighting.hlsl still works
                var defs = Result(6).EnumerateArray().ToList();
                Assert.Contains(defs, loc => loc.GetProperty("uri").GetString()!.EndsWith("CustomLighting.hlsl", StringComparison.OrdinalIgnoreCase));

                // P2: Gentle window/showMessage Info sent exactly once even with 2 degraded shaders opened
                var notices = session.Messages.Where(m => m.TryGetProperty("method", out var method) && method.GetString() == "window/showMessage").ToList();
                var notice = Assert.Single(notices);
                var noticeParams = notice.GetProperty("params");
                Assert.Equal(3, noticeParams.GetProperty("type").GetInt32());
                Assert.Contains("Unity CGIncludes not found", noticeParams.GetProperty("message").GetString());
                Assert.Contains("shaderlab.unity.editorPaths", noticeParams.GetProperty("message").GetString());
            }
            finally
            {
                if (Directory.Exists(root)) { Directory.Delete(root, true); }
            }
        }

        [Fact]
        public async Task MissingUnityIncludesDoesNotNotifyWhenShaderDoesNotIncludeEngineHeaders()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-no-notice-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "Assets"));
            Directory.CreateDirectory(Path.Combine(root, "Packages"));
            Directory.CreateDirectory(Path.Combine(root, "ProjectSettings"));
            File.WriteAllText(Path.Combine(root, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 2099.9.9f1\n");

            string helperPath = Path.Combine(root, "Assets", "CustomOnly.hlsl");
            File.WriteAllText(helperPath, "float4 PureCustom(float x) { return float4(x, x, x, 1); }\n");

            string shaderText =
                "Shader \"Test/PureCustom\"\n" +
                "{\n" +
                "    SubShader\n" +
                "    {\n" +
                "        Pass\n" +
                "        {\n" +
                "            HLSLPROGRAM\n" +
                "            #include \"CustomOnly.hlsl\"\n" +
                "            float4 frag() : SV_Target { return PureCustom(1.0); }\n" +
                "            ENDHLSL\n" +
                "        }\n" +
                "    }\n" +
                "}\n";

            string shaderPath = Path.Combine(root, "Assets", "PureCustom.shader");
            File.WriteAllText(shaderPath, shaderText);
            string uri = new Uri(shaderPath).AbsoluteUri;

            try
            {
                var session = await Run(
                    Request(1, "initialize", JsonSerializer.Serialize(new { rootUri = new Uri(root).AbsoluteUri })),
                    Notify("initialized", "{}"),
                    Open(uri, shaderText, 1),
                    Request(2, "workspace/executeCommand", "{\"command\":\"shaderlab.environmentStatus\"}"));

                var notices = session.Messages.Where(m => m.TryGetProperty("method", out var method) && method.GetString() == "window/showMessage").ToList();
                Assert.Empty(notices);
            }
            finally
            {
                if (Directory.Exists(root)) { Directory.Delete(root, true); }
            }
        }
    }
}
