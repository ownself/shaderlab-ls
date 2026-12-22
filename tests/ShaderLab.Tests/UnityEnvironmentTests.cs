using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class UnityEnvironmentTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "shaderlab-env-" + Guid.NewGuid().ToString("N"));
        public UnityEnvironmentTests()
        {
            Directory.CreateDirectory(Path.Combine(root, "Assets", "Nested"));
            Directory.CreateDirectory(Path.Combine(root, "Packages"));
            Directory.CreateDirectory(Path.Combine(root, "ProjectSettings"));
            File.WriteAllText(Path.Combine(root, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 2022.3.17f1\nm_EditorVersionWithRevision: 2022.3.17f1 (abc123)\n");
        }
        public void Dispose() => Directory.Delete(root, true);

        [Fact]
        public void ActualEditorDirectoryRetainsExactMetadataValidation()
        {
            string editor = Path.Combine(root, "custom-editor");
            Directory.CreateDirectory(Path.Combine(editor, "Data", "CGIncludes"));
            File.WriteAllText(Path.Combine(editor, "Unity.exe"), "fixture");
            var found = UnityEnvironment.Discover(root, new[] { editor }, _ => "2022.3.17f1 (abc123)");
            Assert.Equal(Path.Combine(editor, "Unity.exe"), found.EditorPath);
            Assert.Equal(Path.Combine(editor, "Data", "CGIncludes"), found.UnityIncludeDirectory);
            Assert.Null(UnityEnvironment.Discover(root, new[] { editor }, _ => "2021.3.1f1").EditorPath);
        }
        [Theory]
        [InlineData("2022.3.17f1", "2022.3.17f1")]
        [InlineData("2022.3.17f1 (abc123)", "2022.3.17f1")]
        [InlineData("6000.0.1b2", "6000.0.1b2")]
        [InlineData("2022.3.17", null)]
        [InlineData("Editor 2022.3.17f1", null)]
        [InlineData("2022.3.17f1 garbage", null)]
        public void ProductVersionParserRequiresCanonicalMetadata(string input, string? expected)
            => Assert.Equal(expected, UnityEnvironment.ParseVersion(input));

        [Fact]
        public void NearestValidatedAncestorAndExactVersionWithoutFolderFallback()
        {
            string file = Path.Combine(root, "Assets", "Nested", "a.hlsl");
            Assert.Equal(WorkspaceFileProvider.Normalize(root), UnityEnvironment.FindProject(file));
            string editor = Path.Combine(root, "2022.3.17f1");
            Directory.CreateDirectory(Path.Combine(editor, "Editor", "Data", "CGIncludes"));
            UnityEnvironmentResult result = UnityEnvironment.Discover(root, new[] { editor });
            Assert.Equal("2022.3.17f1", result.Version);
            Assert.Null(result.EditorPath);
            Assert.Null(result.UnityIncludeDirectory);
            Assert.NotEmpty(result.Reasons);
            File.WriteAllText(Path.Combine(root, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 2021.3.1f1\n");
            Assert.Equal("2021.3.1f1", UnityEnvironment.Discover(root, Array.Empty<string>()).Version);
            Directory.Delete(Path.Combine(root, "Packages"));
            Assert.Null(UnityEnvironment.FindProject(file));
            Assert.Null(UnityEnvironment.Discover(root, Array.Empty<string>()).Version);
        }

        [Fact]
        public void FixtureMetadataSelectsExactEditorRejectsAmbiguityRevisionAndMissingIncludes()
        {
            // These files are not Unity executables. Only the internal metadata read is injected.
            string first = Path.Combine(root, "install-one"), second = Path.Combine(root, "install-two");
            foreach (string editor in new[] { first, second })
            {
                Directory.CreateDirectory(Path.Combine(editor, "Editor", "Data", "CGIncludes"));
                File.WriteAllText(Path.Combine(editor, "Editor", "Unity.exe"), "fixture-not-an-executable");
            }
            string? Read(string path) => path.StartsWith(first, StringComparison.Ordinal) ? "2022.3.17f1 (abc123)" : "2021.3.1f1";
            Assert.Equal(Path.Combine(first, "Editor", "Unity.exe"), UnityEnvironment.Discover(root, new[] { first, second }, Read).EditorPath);
            Assert.Equal(Path.Combine(first, "Editor", "Data", "CGIncludes"), UnityEnvironment.Discover(root, new[] { first }, Read).UnityIncludeDirectory);
            var ambiguous = UnityEnvironment.Discover(root, new[] { first, second }, _ => "2022.3.17f1 (abc123)");
            Assert.Null(ambiguous.EditorPath); Assert.Contains(ambiguous.Reasons, reason => reason.Contains("Ambiguous", StringComparison.Ordinal));
            Assert.Null(UnityEnvironment.Discover(root, new[] { first }, _ => "2022.3.17f1 (def456)").EditorPath);
            Assert.Equal(Path.Combine(first, "Editor", "Unity.exe"), UnityEnvironment.Discover(root, new[] { first }, _ => "2022.3.17f1").EditorPath);
            Assert.Null(UnityEnvironment.Discover(root, new[] { first }, _ => "2022.3.17f2").EditorPath);
            Assert.Null(UnityEnvironment.Discover(root, new[] { first }, _ => "not-a-version").EditorPath);
            Directory.Delete(Path.Combine(first, "Editor", "Data", "CGIncludes"));
            Assert.Null(UnityEnvironment.Discover(root, new[] { first }, Read).EditorPath);
        }

        [Theory]
        [InlineData("2020.3.13f1CUSTOM1.1.1062b", "2020.3.13f1CUSTOM1.1.1062b")]
        [InlineData("2020.3.13f1CUSTOM1.1.1062b_9f1355fa5", "2020.3.13f1CUSTOM1.1.1062b")]
        [InlineData("2020.3.13f1CUSTOM1.1.1062b (9f1355fa5)", "2020.3.13f1CUSTOM1.1.1062b")]
        [InlineData("2020.3.13f1CUSTOM1.1.1062b_nothex", null)]
        [InlineData("2020.3.13f1CUSTOM/evil", null)]
        [InlineData(@"2020.3.13f1CUSTOM\evil", null)]
        [InlineData("2020.3.13f1CUSTOM build", null)]
        [InlineData("2020.3.13f1CUSTOM\n", null)]
        public void CustomVersionMetadataIsBoundedAndPreservesVendorIdentity(string input, string? expected)
            => Assert.Equal(expected, UnityEnvironment.ParseVersion(input));

        [Fact]
        public void CustomEditorExecutableUsesExactVendorAndRevisionAndRelativeIncludes()
        {
            const string version = "2020.3.13f1CUSTOM1.1.1062b";
            File.WriteAllText(Path.Combine(root, "ProjectSettings", "ProjectVersion.txt"),
                "m_EditorVersion: " + version + "\nm_EditorVersionWithRevision: " + version + " (9f1355fa5)\n");
            string executable = Path.Combine(root, "WindowsEditor", "Unity.exe");
            string includes = Path.Combine(root, "WindowsEditor", "Data", "CGIncludes");
            Directory.CreateDirectory(includes);
            File.WriteAllText(executable, "fixture-not-an-executable");
            var result = UnityEnvironment.Discover(root, new[] { executable }, _ => version + "_9f1355fa5");
            Assert.Equal(version, result.Version); Assert.Equal(executable, result.EditorPath);
            Assert.Equal(includes, result.UnityIncludeDirectory); Assert.Empty(result.Reasons);
            foreach (string product in new[] { "2020.3.13f1", "2020.3.13f1CUSTOM1.1.1063b_9f1355fa5",
                "2020.3.13f1Other1.1.1062b_9f1355fa5", version + "_abc123" })
            { Assert.Null(UnityEnvironment.Discover(root, new[] { executable }, _ => product).EditorPath); }
            File.WriteAllText(Path.Combine(root, "ProjectSettings", "ProjectVersion.txt"),
                "m_EditorVersion: " + version + "\nm_EditorVersionWithRevision: 2020.3.13f1CUSTOM1.1.1063b (9f1355fa5)\n");
            Assert.Contains("inconsistent", Assert.Single(UnityEnvironment.Discover(root, new[] { executable }, _ => version).Reasons));
            Assert.Null(UnityEnvironment.ParseVersion("2020.3.13f1" + new string('X', 97)));
        }

        [Fact]
        public void InstallationRootAndExecutableNormalizeToOneCandidateButDistinctExecutablesAreAmbiguous()
        {
            string install = Path.Combine(root, "stock");
            string executable = Path.Combine(install, "Editor", "Unity.exe");
            Directory.CreateDirectory(Path.Combine(install, "Editor", "Data", "CGIncludes"));
            File.WriteAllText(executable, "fixture");
            int reads = 0;
            var result = UnityEnvironment.Discover(root, new[] { install, executable, Path.Combine(install, ".", "Editor", "Unity.exe") },
                _ => { reads++; return "2022.3.17f1 (abc123)"; });
            Assert.Equal(executable, result.EditorPath); Assert.Equal(1, reads);
            string other = Path.Combine(root, "custom", "Unity.exe");
            Directory.CreateDirectory(Path.Combine(root, "custom", "Data", "CGIncludes"));
            File.WriteAllText(other, "fixture");
            Assert.Contains(UnityEnvironment.Discover(root, new[] { install, other }, _ => "2022.3.17f1 (abc123)").Reasons,
                reason => reason.Contains("Ambiguous", StringComparison.Ordinal));
            string wrongName = Path.Combine(root, "custom", "Other.exe");
            File.WriteAllText(wrongName, "fixture");
            Assert.Null(UnityEnvironment.Discover(root, new[] { wrongName }, _ => "2022.3.17f1").EditorPath);
            Directory.Delete(Path.Combine(root, "custom", "Data", "CGIncludes"));
            Assert.Null(UnityEnvironment.Discover(root, new[] { other }, _ => "2022.3.17f1").EditorPath);
        }

        [Fact]
        public void MissingInvalidAndCancelledVersionDiscovery()
        {
            File.WriteAllText(Path.Combine(root, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: nope\n");
            Assert.Null(UnityEnvironment.Discover(root, Array.Empty<string>()).Version);
            File.WriteAllText(Path.Combine(root, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 2022.3.17f1\nm_EditorVersionWithRevision: 2021.3.1f1 (abc)\n");
            Assert.Contains("inconsistent", Assert.Single(UnityEnvironment.Discover(root, Array.Empty<string>()).Reasons));
            Assert.Throws<OperationCanceledException>(() => UnityEnvironment.Discover(root, Array.Empty<string>(), new CancellationToken(true)));
        }
    }

    public sealed partial class LspServerTests
    {
        [Fact]
        public async Task UnityEnvironmentAutoRootStatusDisableResetAndExplicitOverride()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-lsp-env-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(root, "Assets")); Directory.CreateDirectory(Path.Combine(root, "Packages")); Directory.CreateDirectory(Path.Combine(root, "ProjectSettings"));
            File.WriteAllText(Path.Combine(root, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 2022.3.17f1\n");
            try
            {
                string command = "{\"command\":\"shaderlab.environmentStatus\"}";
                var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { rootUri = new Uri(root).AbsoluteUri })), Notify("initialized", "{}"),
                    Request(2, "workspace/executeCommand", command),
                    Notify("workspace/didChangeConfiguration", "{\"settings\":{\"includes\":null}}"),
                    Notify("workspace/didChangeConfiguration", "{\"settings\":{\"diagnostics\":false}}"),
                    Request(3, "workspace/executeCommand", command),
                    Notify("workspace/didChangeConfiguration", "{\"settings\":{\"includes\":\"auto\"}}"),
                    Request(4, "workspace/executeCommand", command),
                    Notify("workspace/didChangeConfiguration", JsonSerializer.Serialize(new { settings = new { includes = new { projectRoot = root, unityIncludeDirectory = root } } })),
                    Request(5, "workspace/executeCommand", command));
                JsonElement Status(int id) => session.Messages.Single(m => m.TryGetProperty("id", out var value) && value.GetInt32() == id).GetProperty("result");
                Assert.Equal(WorkspaceFileProvider.Normalize(root), Status(2).GetProperty("projectRoot").GetString());
                Assert.Equal("2022.3.17f1", Status(2).GetProperty("version").GetString());
                Assert.True(Status(3).GetProperty("disabled").GetBoolean());
                Assert.Equal("auto", Status(4).GetProperty("mode").GetString());
                Assert.Equal("explicit", Status(5).GetProperty("mode").GetString());
                Assert.Equal(WorkspaceFileProvider.Normalize(root), Status(5).GetProperty("unityIncludeDirectory").GetString());
                var ancestor = await Run(Request(1, "initialize", "{}"), Notify("initialized", "{}"), Open(new Uri(Path.Combine(root, "Assets", "a.shader")).AbsoluteUri, "Shader \"A\" {}", 1), Request(2, "workspace/executeCommand", command));
                Assert.Equal(WorkspaceFileProvider.Normalize(root), ancestor.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 2).GetProperty("result").GetProperty("projectRoot").GetString());
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
