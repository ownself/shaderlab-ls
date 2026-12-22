using System;
using System.IO;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class M5CrossPlatformAndInfrastructureTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "m5-env-" + Guid.NewGuid().ToString("N"));

        public M5CrossPlatformAndInfrastructureTests()
        {
            Directory.CreateDirectory(Path.Combine(root, "Assets"));
            Directory.CreateDirectory(Path.Combine(root, "Packages"));
            Directory.CreateDirectory(Path.Combine(root, "ProjectSettings"));
            File.WriteAllText(Path.Combine(root, "ProjectSettings", "ProjectVersion.txt"),
                "m_EditorVersion: 2022.3.17f1\nm_EditorVersionWithRevision: 2022.3.17f1 (abc123)\n");
        }

        public void Dispose()
        {
            if (Directory.Exists(root)) { Directory.Delete(root, true); }
        }

        [Fact]
        public void MacOsUnityAppBundleAndInfoPlistDiscoveryWorksCrossPlatform()
        {
            string versionRoot = Path.Combine(root, "Hub", "2022.3.17f1");
            string appBundle = Path.Combine(versionRoot, "Unity.app");
            string macOsDir = Path.Combine(appBundle, "Contents", "MacOS");
            string includesDir = Path.Combine(appBundle, "Contents", "CGIncludes");
            Directory.CreateDirectory(macOsDir);
            Directory.CreateDirectory(includesDir);
            string binary = Path.Combine(macOsDir, "Unity");
            File.WriteAllText(binary, "mac-fixture");
            File.WriteAllText(Path.Combine(appBundle, "Contents", "Info.plist"),
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
                "<plist version=\"1.0\"><dict>\n" +
                "  <key>CFBundleVersion</key><string>2022.3.17f1</string>\n" +
                "  <key>UnityBuildNumber</key><string>2022.3.17f1 (abc123)</string>\n" +
                "</dict></plist>\n");

            Assert.Equal(binary, UnityEnvironment.NormalizeEditorExecutable(appBundle));
            Assert.Equal(binary, UnityEnvironment.NormalizeEditorExecutable(versionRoot));
            Assert.Equal(includesDir, UnityEnvironment.ResolveIncludeDirectory(binary));

            var discovered = UnityEnvironment.Discover(root, new[] { versionRoot });
            Assert.Equal("2022.3.17f1", discovered.Version);
            Assert.Equal(binary, discovered.EditorPath);
            Assert.Equal(includesDir, discovered.UnityIncludeDirectory);
            Assert.Empty(discovered.Reasons);

            // Revision mismatch in Info.plist must still reject.
            File.WriteAllText(Path.Combine(appBundle, "Contents", "Info.plist"),
                "<plist><dict><key>UnityBuildNumber</key><string>2022.3.17f1 (deadbeef)</string></dict></plist>");
            Assert.Null(UnityEnvironment.Discover(root, new[] { versionRoot }).EditorPath);
        }

        [Fact]
        public void LinuxUnityBinaryAndVersionMetadataDiscoveryAndHubFallbackWork()
        {
            string hubRoot = Path.Combine(root, "UnityHubEditors");
            string versionRoot = Path.Combine(hubRoot, "2022.3.17f1");
            string editorDir = Path.Combine(versionRoot, "Editor");
            string includesDir = Path.Combine(editorDir, "Data", "CGIncludes");
            Directory.CreateDirectory(includesDir);
            string binary = Path.Combine(editorDir, "Unity");
            File.WriteAllText(binary, "linux-fixture");

            // Without verified metadata file, folder name alone must NOT match.
            Assert.Null(UnityEnvironment.DiscoverWithHubFallback(root, Array.Empty<string>(), new[] { hubRoot }).EditorPath);

            // With verified metadata file, Hub fallback resolves exact editor & CGIncludes.
            File.WriteAllText(Path.Combine(editorDir, "Data", "Version.txt"), "m_EditorVersion: 2022.3.17f1 (abc123)\n");
            var found = UnityEnvironment.DiscoverWithHubFallback(root, Array.Empty<string>(), new[] { hubRoot });
            Assert.Equal(binary, found.EditorPath);
            Assert.Equal(includesDir, found.UnityIncludeDirectory);

            // Explicit editorPaths always takes precedence over Hub roots.
            var explicitMismatch = UnityEnvironment.DiscoverWithHubFallback(root, new[] { Path.Combine(root, "nonexistent") }, new[] { hubRoot });
            Assert.Null(explicitMismatch.EditorPath);
        }

        [Fact]
        public void SharedHlslTokenLookupAndWorkBudgetHonorBoundsAndCancellation()
        {
            var source = new TextSnapshot("float alpha = 1.0;\nfloat beta = alpha;", 1);
            var hlsl = HlslLexer.Lex(HlslSource.FromDocument(source));
            int alphaPos = source.Text.IndexOf("alpha", StringComparison.Ordinal);
            var tok = HlslTokenLookup.FindToken(hlsl.Tokens, alphaPos + 2);
            Assert.NotNull(tok);
            Assert.Equal("alpha", tok!.Text);
            Assert.Equal(-1, HlslTokenLookup.FindIndex(hlsl.Tokens, alphaPos + 5, allowImmediateEnd: false));
            Assert.True(HlslTokenLookup.FindIndex(hlsl.Tokens, alphaPos + 5, allowImmediateEnd: true) >= 0);

            var shader = ShaderLabLexer.Lex(new TextSnapshot("Shader \"T\" { SubShader { Pass { Cull Back } } }", 1));
            var cullTok = HlslTokenLookup.FindSyntaxToken(shader.Tokens, "Shader \"T\" { SubShader { Pass { ".Length + 1);
            Assert.NotNull(cullTok);
            Assert.Equal("Cull", cullTok!.Text);

            int parentTicks = 0;
            var guarded = new WorkBudget(2, "limit hit", CancellationToken.None, parentTick: () => parentTicks++);
            guarded.Tick();
            guarded.Tick();
            Assert.Equal(2, parentTicks);
            Assert.Throws<GuardedQueryBudgetException>(() => guarded.Tick());

            var workspaceBudget = new WorkBudget(1, "ws limit", CancellationToken.None, workspaceLimitException: true);
            workspaceBudget.Tick();
            Assert.Throws<WorkspaceResourceLimitException>(() => workspaceBudget.Tick());

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var cancelled = new WorkBudget(100, "cancelled", cts.Token);
            Assert.Throws<OperationCanceledException>(() => cancelled.Tick());
        }

        [Theory]
        [InlineData("HLSLPROGRAM")]
        [InlineData("HLSLINCLUDE")]
        [InlineData("CGPROGRAM")]
        [InlineData("CGINCLUDE")]
        public void HoverProviderBlockCopyReflectsCurrentCapabilities(string block)
        {
            string text = $"Shader \"T\" {{ SubShader {{ Pass {{ {block}\nfloat x;\nEND{(block.StartsWith("CG") ? "CG" : "HLSL")} }} }} }}";
            var store = new DocumentStore();
            store.Open("file:///copy.shader", "shaderlab", text, 1);
            var analysis = new DocumentAnalysis(store.Get("file:///copy.shader")!);
            var hover = HoverProvider.Build(analysis, text.IndexOf(block, StringComparison.Ordinal) + 1);
            Assert.NotNull(hover);
            Assert.Equal("plaintext", hover!.Contents.Kind);
            Assert.DoesNotContain("not analyzed", hover.Contents.Value, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("not resolved", hover.Contents.Value, StringComparison.OrdinalIgnoreCase);
        }
    }
}
