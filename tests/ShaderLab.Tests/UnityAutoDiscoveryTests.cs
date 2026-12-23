using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class UnityAutoDiscoveryUnitTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "shaderlab-autodiscovery-" + Guid.NewGuid().ToString("N"));

        public UnityAutoDiscoveryUnitTests()
        {
            Directory.CreateDirectory(Path.Combine(root, "Assets"));
            Directory.CreateDirectory(Path.Combine(root, "Packages"));
            Directory.CreateDirectory(Path.Combine(root, "ProjectSettings"));
            Directory.CreateDirectory(Path.Combine(root, "Library"));
        }

        public void Dispose()
        {
            if (Directory.Exists(root)) { Directory.Delete(root, true); }
        }

        private string CreateFakeEditor(string baseDir, string folderName, string versionLine)
        {
            string versionDir = Path.Combine(baseDir, folderName);
            string editorDir = Path.Combine(versionDir, "Editor");
            string dataDir = Path.Combine(editorDir, "Data");
            string includesDir = Path.Combine(dataDir, "CGIncludes");
            Directory.CreateDirectory(includesDir);
            string binary = Path.Combine(editorDir, "Unity");
            File.WriteAllText(binary, "fixture-unity-binary");
            File.WriteAllText(Path.Combine(dataDir, "Version.txt"), "m_EditorVersion: " + versionLine + "\n");
            File.WriteAllText(Path.Combine(includesDir, "UnityCG.cginc"), "float4 UnityObjectToClipPos(float3 pos) { return float4(pos, 1.0); }\n");
            return binary;
        }

        [Fact]
        public void ParseEditorInstanceJsonExtractsAppPathContentsParentAndProcessId()
        {
            string appPath = Path.Combine(root, "Ed1", "Editor", "Unity.exe");
            string contentsPath = Path.Combine(root, "Ed2", "Editor", "Data");
            string pidExe = Path.Combine(root, "Ed3", "Editor", "Unity.exe");
            string json = JsonSerializer.Serialize(new
            {
                process_id = 4242,
                version = "2022.3.17f1",
                app_path = appPath,
                app_contents_path = contentsPath
            });

            var paths = UnityEnvironment.ParseEditorInstanceJson(json, pid => pid == 4242 ? pidExe : null);
            Assert.Equal(3, paths.Count);
            Assert.Equal(WorkspaceFileProvider.Normalize(appPath), paths[0]);
            Assert.Equal(WorkspaceFileProvider.Normalize(Path.GetDirectoryName(contentsPath)!), paths[1]);
            Assert.Equal(WorkspaceFileProvider.Normalize(pidExe), paths[2]);

            Assert.Empty(UnityEnvironment.ParseEditorInstanceJson("{bad-json"));
            Assert.Empty(UnityEnvironment.ParseEditorInstanceJson("{\"app_path\":\"relative/Unity.exe\"}"));
        }

        [Fact]
        public void ExpandEditorPathExpandsParentDirectoryOneLevelOnly()
        {
            string parentDir = Path.Combine(root, "AllEditors");
            string binA = CreateFakeEditor(parentDir, "2021.3.1f1", "2021.3.1f1 (111111)");
            string binB = CreateFakeEditor(parentDir, "2022.3.17f1", "2022.3.17f1 (222222)");
            Directory.CreateDirectory(Path.Combine(parentDir, "NotAnEditor"));

            var expanded = UnityEnvironment.ExpandEditorPath(parentDir);
            Assert.Equal(2, expanded.Count);
            Assert.Contains(WorkspaceFileProvider.Normalize(Path.Combine(parentDir, "2021.3.1f1")), expanded);
            Assert.Contains(WorkspaceFileProvider.Normalize(Path.Combine(parentDir, "2022.3.17f1")), expanded);

            // Direct editor root or executable does not expand further
            var single = UnityEnvironment.ExpandEditorPath(Path.Combine(parentDir, "2022.3.17f1"));
            Assert.Single(single);
            var singleExe = UnityEnvironment.ExpandEditorPath(binA);
            Assert.Single(singleExe);
            Assert.Equal(WorkspaceFileProvider.Normalize(binA), singleExe[0]);
            Assert.True(File.Exists(binB));
        }

        [Fact]
        public void DiscoverBestSelectsTieredMatchesAndBreaksTiesBySourcePriority()
        {
            File.WriteAllText(Path.Combine(root, "ProjectSettings", "ProjectVersion.txt"),
                "m_EditorVersion: 2022.3.17f1\nm_EditorVersionWithRevision: 2022.3.17f1 (abcdef)\n");

            string pool = Path.Combine(root, "Pool");
            string otherMinor = CreateFakeEditor(pool, "2021.3.17f1", "2021.3.17f1 (111111)");
            string olderPatch = CreateFakeEditor(pool, "2022.3.15f1", "2022.3.15f1 (222222)");
            string newerPatch = CreateFakeEditor(pool, "2022.3.19f1", "2022.3.19f1 (333333)");
            string customVendor = CreateFakeEditor(pool, "2022.3.17f1CUSTOM1", "2022.3.17f1CUSTOM1 (444444)");
            string versionDiffRev = CreateFakeEditor(pool, "2022.3.17f1_diffrev", "2022.3.17f1 (999999)");
            string exactHub = CreateFakeEditor(pool, "2022.3.17f1_hub", "2022.3.17f1 (abcdef)");
            string exactRunning = CreateFakeEditor(pool, "2022.3.17f1_run", "2022.3.17f1 (abcdef)");
            string exactExplicit = CreateFakeEditor(pool, "2022.3.17f1_exp", "2022.3.17f1 (abcdef)");

            var versions = new Dictionary<string, string>(WorkspaceFileProvider.PathComparer)
            {
                [otherMinor] = "2021.3.17f1 (111111)",
                [olderPatch] = "2022.3.15f1 (222222)",
                [newerPatch] = "2022.3.19f1 (333333)",
                [customVendor] = "2022.3.17f1CUSTOM1 (444444)",
                [versionDiffRev] = "2022.3.17f1 (999999)",
                [exactHub] = "2022.3.17f1 (abcdef)",
                [exactRunning] = "2022.3.17f1 (abcdef)",
                [exactExplicit] = "2022.3.17f1 (abcdef)"
            };
            string? ReadVer(string exe) => versions.TryGetValue(exe, out string? v) ? v : null;

            // 1. Different Major.Minor alone -> none
            var noMatch = UnityEnvironment.DiscoverBest(root, new[] { otherMinor }, allowCompatible: true, enableAutoDiscovery: false, ReadVer);
            Assert.Null(noMatch.EditorPath);
            Assert.Equal("none", noMatch.MatchQuality);
            Assert.Equal("none", noMatch.SelectedSource);

            // 2. Minor compatible: prefers same vendor (stock over CUSTOM) and prefers newer patch when distance ties (19 vs 15, dist=2)
            var minor = UnityEnvironment.DiscoverBest(root, new[] { otherMinor, olderPatch, newerPatch, customVendor }, allowCompatible: true, enableAutoDiscovery: false, ReadVer);
            Assert.Equal(newerPatch, minor.EditorPath);
            Assert.Equal("minorCompatible", minor.MatchQuality);
            Assert.Equal("2022.3.19f1", minor.MatchedVersion);
            Assert.Equal("editorPaths", minor.SelectedSource);

            // 3. Exact strict mode rejects minorCompatible and versionExact
            var strictRejectMinor = UnityEnvironment.DiscoverBest(root, new[] { newerPatch, versionDiffRev }, allowCompatible: false, enableAutoDiscovery: false, ReadVer);
            Assert.Null(strictRejectMinor.EditorPath);
            Assert.Equal("none", strictRejectMinor.MatchQuality);

            // 4. versionExact (same version, different revision) beats minorCompatible
            var verExact = UnityEnvironment.DiscoverBest(root, new[] { newerPatch, versionDiffRev }, allowCompatible: true, enableAutoDiscovery: false, ReadVer);
            Assert.Equal(versionDiffRev, verExact.EditorPath);
            Assert.Equal("versionExact", verExact.MatchQuality);

            // 5. Merged multi-source: explicit mismatch still lets runningProcess supply exact match
            var fromRunning = UnityEnvironment.DiscoverBest(root, new[] { otherMinor }, allowCompatible: true, enableAutoDiscovery: true, ReadVer,
                probeRunningProcesses: () => new[] { exactRunning }, hubRoots: Array.Empty<string>());
            Assert.Equal(exactRunning, fromRunning.EditorPath);
            Assert.Equal("exact", fromRunning.MatchQuality);
            Assert.Equal("runningProcess", fromRunning.SelectedSource);

            // 6. Source priority breaks ties for duplicate exact matches: editorPaths > editorInstance > runningProcess > unityHub
            File.WriteAllText(Path.Combine(root, "Library", "EditorInstance.json"),
                JsonSerializer.Serialize(new { app_path = exactHub }));
            var tieEditorPaths = UnityEnvironment.DiscoverBest(root, new[] { exactExplicit }, allowCompatible: true, enableAutoDiscovery: true, ReadVer,
                probeRunningProcesses: () => new[] { exactRunning }, hubRoots: Array.Empty<string>());
            Assert.Equal(exactExplicit, tieEditorPaths.EditorPath);
            Assert.Equal("editorPaths", tieEditorPaths.SelectedSource);

            var tieInstance = UnityEnvironment.DiscoverBest(root, Array.Empty<string>(), allowCompatible: true, enableAutoDiscovery: true, ReadVer,
                probeRunningProcesses: () => new[] { exactRunning }, hubRoots: Array.Empty<string>());
            Assert.Equal(exactHub, tieInstance.EditorPath);
            Assert.Equal("editorInstance", tieInstance.SelectedSource);

            // 7. autoDiscovery=false ignores EditorInstance.json and runningProcess
            var disabledAuto = UnityEnvironment.DiscoverBest(root, Array.Empty<string>(), allowCompatible: true, enableAutoDiscovery: false, ReadVer,
                probeRunningProcesses: () => new[] { exactRunning }, hubRoots: Array.Empty<string>());
            Assert.Null(disabledAuto.EditorPath);
            Assert.Equal("none", disabledAuto.MatchQuality);
        }

        [Fact]
        public void Unity6ResourcesCgIncludesLayoutIsResolvedAndVerified()
        {
            File.WriteAllText(Path.Combine(root, "ProjectSettings", "ProjectVersion.txt"),
                "m_EditorVersion: 6000.6.7f1\nm_EditorVersionWithRevision: 6000.6.7f1 (b22767f04f04)\n");

            string versionDir = Path.Combine(root, "Unity6Editors", "6000.6.7f1");
            string editorDir = Path.Combine(versionDir, "Editor");
            string resourcesIncludes = Path.Combine(editorDir, "Data", "Resources", "CGIncludes");
            Directory.CreateDirectory(resourcesIncludes);
            string binary = Path.Combine(editorDir, "Unity");
            File.WriteAllText(binary, "unity6-fixture");
            File.WriteAllText(Path.Combine(editorDir, "Data", "Version.txt"), "m_EditorVersion: 6000.6.7f1 (b22767f04f04)\n");
            File.WriteAllText(Path.Combine(resourcesIncludes, "UnityCG.cginc"), "float4 UnityObjectToClipPos(float3 p) { return float4(p, 1); }\n");

            Assert.Equal(WorkspaceFileProvider.Normalize(resourcesIncludes), WorkspaceFileProvider.Normalize(UnityEnvironment.ResolveIncludeDirectory(binary)));

            var discovered = UnityEnvironment.DiscoverBest(root, new[] { versionDir }, allowCompatible: false, enableAutoDiscovery: false);
            Assert.Equal("6000.6.7f1", discovered.Version);
            Assert.Equal("exact", discovered.MatchQuality);
            Assert.Equal(WorkspaceFileProvider.Normalize(binary), discovered.EditorPath);
            Assert.Equal(WorkspaceFileProvider.Normalize(resourcesIncludes), discovered.UnityIncludeDirectory);
            Assert.Empty(discovered.Reasons);
        }

        [Fact]
        public void Unity6BuiltinPackagesResolveFromHashPackageCacheAndEditorBuiltInFallback()
        {
            File.WriteAllText(Path.Combine(root, "Packages", "manifest.json"),
                "{\"dependencies\":{\"com.unity.render-pipelines.universal\":\"17.6.0\"}}");
            File.WriteAllText(Path.Combine(root, "Packages", "packages-lock.json"),
                "{\"dependencies\":{" +
                "\"com.unity.render-pipelines.universal\":{\"version\":\"17.6.0\",\"depth\":0,\"source\":\"builtin\"}," +
                "\"com.unity.render-pipelines.core\":{\"version\":\"17.6.0\",\"depth\":1,\"source\":\"builtin\"}" +
                "}}");

            // 1. Unity 6 hash-suffixed PackageCache directory for builtin URP
            string urpCacheDir = Path.Combine(root, "Library", "PackageCache", "com.unity.render-pipelines.universal@ffe395a3a1d1");
            Directory.CreateDirectory(Path.Combine(urpCacheDir, "ShaderLibrary"));
            File.WriteAllText(Path.Combine(urpCacheDir, "package.json"),
                "{\"name\":\"com.unity.render-pipelines.universal\",\"version\":\"17.6.0\"}");
            string urpCoreHlsl = Path.Combine(urpCacheDir, "ShaderLibrary", "Core.hlsl");
            File.WriteAllText(urpCoreHlsl, "#define URP_17_6 1\n");

            // 2. Builtin Core package absent from PackageCache, resolved via Editor's Data/Resources/PackageManager/BuiltInPackages fallback
            string editorResourcesDir = Path.Combine(root, "Unity6Editor", "Editor", "Data", "Resources");
            string cgIncludes = Path.Combine(editorResourcesDir, "CGIncludes");
            Directory.CreateDirectory(cgIncludes);
            string builtInCoreDir = Path.Combine(editorResourcesDir, "PackageManager", "BuiltInPackages", "com.unity.render-pipelines.core");
            Directory.CreateDirectory(Path.Combine(builtInCoreDir, "ShaderLibrary"));
            File.WriteAllText(Path.Combine(builtInCoreDir, "package.json"),
                "{\"name\":\"com.unity.render-pipelines.core\",\"version\":\"17.6.0\"}");
            string coreColorHlsl = Path.Combine(builtInCoreDir, "ShaderLibrary", "Color.hlsl");
            File.WriteAllText(coreColorHlsl, "float3 SRGBToLinear(float3 c) { return c; }\n");

            string hostShader = Path.Combine(root, "Assets", "Test.shader");
            File.WriteAllText(hostShader, "Shader \"T\" {}");

            var provider = new WorkspaceFileProvider(new DocumentStore());
            var resolver = new IncludeResolver(provider);
            var config = new IncludeConfiguration(root, unityIncludeDirectory: cgIncludes);

            var urpRes = resolver.Resolve(hostShader, "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl", angled: false, config);
            Assert.NotNull(urpRes.File);
            Assert.Equal(WorkspaceFileProvider.Normalize(urpCoreHlsl), urpRes.File!.Path);

            var coreRes = resolver.Resolve(hostShader, "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl", angled: false, config);
            Assert.NotNull(coreRes.File);
            Assert.Equal(WorkspaceFileProvider.Normalize(coreColorHlsl), coreRes.File!.Path);

            // Version mismatch in BuiltInPackages must still be rejected strictly
            File.WriteAllText(Path.Combine(builtInCoreDir, "package.json"),
                "{\"name\":\"com.unity.render-pipelines.core\",\"version\":\"14.0.0\"}");
            var mismatchRes = resolver.Resolve(hostShader, "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl", angled: false, config);
            Assert.Null(mismatchRes.File);
        }
    }

    public sealed partial class LspServerTests
    {
        private static string CreateCrossPlatformFakeUnity(string parentDir, string folderName, string versionLine)
        {
            string versionDir = Path.Combine(parentDir, folderName);
            string editorDir = Path.Combine(versionDir, "Editor");
            string dataDir = Path.Combine(editorDir, "Data");
            string includesDir = Path.Combine(dataDir, "CGIncludes");
            Directory.CreateDirectory(includesDir);
            string binary = Path.Combine(editorDir, "Unity");
            File.WriteAllText(binary, "fixture-unity-binary");
            File.WriteAllText(Path.Combine(dataDir, "Version.txt"), "m_EditorVersion: " + versionLine + "\n");
            File.WriteAllText(Path.Combine(includesDir, "UnityCG.cginc"),
                "float4 UnityObjectToClipPos(float3 pos)\n{\n    return float4(pos, 1.0);\n}\n");
            return binary;
        }

        [Fact]
        public async Task LspAutoDiscoversUnityFromEditorInstanceJsonWithCompatibleFallbackAndExactToggle()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-lsp-inst-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "Assets"));
            Directory.CreateDirectory(Path.Combine(root, "Packages"));
            Directory.CreateDirectory(Path.Combine(root, "ProjectSettings"));
            Directory.CreateDirectory(Path.Combine(root, "Library"));
            File.WriteAllText(Path.Combine(root, "ProjectSettings", "ProjectVersion.txt"),
                "m_EditorVersion: 2099.3.17f1\nm_EditorVersionWithRevision: 2099.3.17f1 (abc123)\n");

            string editorsRoot = Path.Combine(root, "_FakeEditors");
            string binary = CreateCrossPlatformFakeUnity(editorsRoot, "2099.3.20f1", "2099.3.20f1 (def456)");
            File.WriteAllText(Path.Combine(root, "Library", "EditorInstance.json"),
                JsonSerializer.Serialize(new { process_id = 0, version = "2099.3.20f1", app_path = binary }));

            string shaderText =
                "Shader \"Test/AutoInstance\"\n" +
                "{\n" +
                "    SubShader\n" +
                "    {\n" +
                "        Pass\n" +
                "        {\n" +
                "            CGPROGRAM\n" +
                "            #include \"UnityCG.cginc\"\n" +
                "            float4 vert(float3 pos) : SV_POSITION\n" +
                "            {\n" +
                "                return UnityObjectToClipPos(pos);\n" +
                "            }\n" +
                "            ENDCG\n" +
                "        }\n" +
                "    }\n" +
                "}\n";
            string shaderPath = Path.Combine(root, "Assets", "AutoInstance.shader");
            File.WriteAllText(shaderPath, shaderText);
            string uri = new Uri(shaderPath).AbsoluteUri;
            int colCall = "                return ".Length + 2;

            try
            {
                string envCmd = "{\"command\":\"shaderlab.environmentStatus\"}";
                var session = await Run(
                    Request(1, "initialize", JsonSerializer.Serialize(new { rootUri = new Uri(root).AbsoluteUri })),
                    Notify("initialized", "{}"),
                    Open(uri, shaderText, 1),
                    Request(2, "workspace/executeCommand", envCmd),
                    Request(3, "textDocument/definition", JsonSerializer.Serialize(new { textDocument = new { uri }, position = new { line = 10, character = colCall } })),
                    Notify("workspace/didChangeConfiguration", "{\"settings\":{\"unity\":{\"versionMatching\":\"exact\"}}}"),
                    Request(4, "workspace/executeCommand", envCmd));

                JsonElement Result(int id) => session.Messages.Single(m => m.TryGetProperty("id", out var v) && v.GetInt32() == id).GetProperty("result");

                JsonElement statusCompatible = Result(2);
                Assert.Equal("minorCompatible", statusCompatible.GetProperty("matchQuality").GetString());
                Assert.Equal("editorInstance", statusCompatible.GetProperty("selectedSource").GetString());
                Assert.Equal("2099.3.20f1", statusCompatible.GetProperty("matchedVersion").GetString());
                Assert.Equal(WorkspaceFileProvider.Normalize(binary), statusCompatible.GetProperty("editorPath").GetString());
                Assert.Equal("compatible", statusCompatible.GetProperty("versionMatching").GetString());

                // Definition jumps directly into UnityCG.cginc discovered from Library/EditorInstance.json
                var defs = Result(3).EnumerateArray().ToList();
                Assert.Contains(defs, loc => loc.GetProperty("uri").GetString()!.EndsWith("UnityCG.cginc", StringComparison.OrdinalIgnoreCase));

                // Switching to exact rejects the 2099.3.20f1 minor-compatible match and triggers the single degraded notice
                JsonElement statusExact = Result(4);
                Assert.Equal("exact", statusExact.GetProperty("versionMatching").GetString());
                Assert.Equal("none", statusExact.GetProperty("matchQuality").GetString());
                Assert.Equal(JsonValueKind.Null, statusExact.GetProperty("editorPath").ValueKind);

                // Verify NO notice was sent before switching to exact (i.e. while EditorInstance.json resolved CGIncludes),
                // and exactly one Info notice was sent after switching to exact.
                int defResponseIdx = session.Messages.FindIndex(m => m.TryGetProperty("id", out var v) && v.GetInt32() == 3);
                var noticesWithIndex = session.Messages
                    .Select((m, idx) => (m, idx))
                    .Where(p => p.m.TryGetProperty("method", out var method) && method.GetString() == "window/showMessage")
                    .ToList();
                var singleNotice = Assert.Single(noticesWithIndex);
                Assert.True(singleNotice.idx > defResponseIdx);
            }
            finally
            {
                if (Directory.Exists(root)) { Directory.Delete(root, true); }
            }
        }

        [Fact]
        public async Task LspExpandsMultiVersionParentDirectoryInEditorPathsAndHonorsAutoDiscoveryToggle()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-lsp-parent-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "Assets"));
            Directory.CreateDirectory(Path.Combine(root, "Packages"));
            Directory.CreateDirectory(Path.Combine(root, "ProjectSettings"));
            File.WriteAllText(Path.Combine(root, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 2099.3.17f1\n");

            string allEditors = Path.Combine(root, "_AllEditors");
            CreateCrossPlatformFakeUnity(allEditors, "2099.1.5f1", "2099.1.5f1 (111111)");
            string bestBin = CreateCrossPlatformFakeUnity(allEditors, "2099.3.19f1", "2099.3.19f1 (222222)");

            try
            {
                string envCmd = "{\"command\":\"shaderlab.environmentStatus\"}";
                var initOpts = new
                {
                    rootUri = new Uri(root).AbsoluteUri,
                    initializationOptions = new
                    {
                        unity = new
                        {
                            editorPaths = new[] { allEditors },
                            autoDiscovery = false
                        }
                    }
                };
                var session = await Run(
                    Request(1, "initialize", JsonSerializer.Serialize(initOpts)),
                    Notify("initialized", "{}"),
                    Request(2, "workspace/executeCommand", envCmd));

                JsonElement status = session.Messages.Single(m => m.TryGetProperty("id", out var v) && v.GetInt32() == 2).GetProperty("result");
                Assert.False(status.GetProperty("autoDiscovery").GetBoolean());
                Assert.Equal("minorCompatible", status.GetProperty("matchQuality").GetString());
                Assert.Equal("editorPaths", status.GetProperty("selectedSource").GetString());
                Assert.Equal("2099.3.19f1", status.GetProperty("matchedVersion").GetString());
                Assert.Equal(WorkspaceFileProvider.Normalize(bestBin), status.GetProperty("editorPath").GetString());
            }
            finally
            {
                if (Directory.Exists(root)) { Directory.Delete(root, true); }
            }
        }
    }
}
