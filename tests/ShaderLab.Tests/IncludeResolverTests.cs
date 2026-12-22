using System;
using System.IO;
using System.Text.Json;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class IncludeResolverTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "shaderlab-include-" + Guid.NewGuid().ToString("N"));
        private readonly DocumentStore documents = new DocumentStore();
        private string Put(string relative, string text)
        {
            string path = Path.Combine(root, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); return path;
        }
        private IncludeResolver Resolver() { return new IncludeResolver(new WorkspaceFileProvider(documents)); }
        [Fact]
        public void SearchOrderIsRelativeThenConfiguredThenUnityAndAngledSkipsRelative()
        {
            string main = Put("Assets/main.hlsl", "");
            Put("Assets/common.hlsl", "relative"); Put("Search/common.hlsl", "configured"); Put("Unity/common.hlsl", "unity");
            IncludeConfiguration config = new IncludeConfiguration(root, new[] { Path.Combine(root, "Search"), Path.Combine(root, "Search", ".") }, Path.Combine(root, "Unity"));
            Assert.Single(config.SearchDirectories);
            Assert.Equal("relative", Resolver().Resolve(main, "common.hlsl", false, config).File!.Snapshot.Text);
            Assert.Equal("configured", Resolver().Resolve(main, "common.hlsl", true, config).File!.Snapshot.Text);
            IncludeResolution missing = Resolver().Resolve(main, "absent.hlsl", false, config);
            Assert.Null(missing.File); Assert.Equal(3, missing.Attempts.Count); Assert.NotNull(missing.Problem);
        }
        [Fact]
        public void OpenOverlayOverridesDiskAndCanExistBeforeSave()
        {
            string path = Put("Assets/common.hlsl", "disk");
            string uri = new Uri(path).AbsoluteUri;
            documents.Open(uri, "hlsl", "unsaved", 7);
            WorkspaceFileProvider provider = new WorkspaceFileProvider(documents);
            WorkspaceFile captured = provider.Read(path)!;
            Assert.True(captured.IsOverlay); Assert.Equal(7, captured.Snapshot.Version);
            documents.Close(uri);
            Assert.Equal("disk", provider.Read(path)!.Snapshot.Text);
            Assert.Equal("unsaved", captured.Snapshot.Text);
            string newPath = Path.Combine(root, "Assets", "new.hlsl");
            documents.Open(new Uri(newPath).AbsoluteUri, "hlsl", "new unsaved", 1);
            Assert.Equal("new unsaved", provider.Read(newPath)!.Snapshot.Text);
        }
        [Fact]
        public void AssetsPathsAreAnchoredAndCannotEscape()
        {
            string main = Put("Nested/main.hlsl", ""); Put("Assets/a.hlsl", "asset");
            IncludeConfiguration config = new IncludeConfiguration(root);
            Assert.Equal("asset", Resolver().Resolve(main, "Assets/a.hlsl", true, config).File!.Snapshot.Text);
            Assert.Null(Resolver().Resolve(main, "Assets/../../escape.hlsl", false, config).File);
            Assert.Null(Resolver().Resolve(main, "C:/absolute.hlsl", false, config).File);
            Assert.Throws<ArgumentException>(() => new IncludeConfiguration("relative"));
        }
        private void Package(string relative, string name, string version)
        { Put(relative + "/package.json", "{\"name\":\"" + name + "\",\"version\":\"" + version + "\"}"); Put(relative + "/a.hlsl", version); }
        [Fact]
        public void LockedRegistryVersionWinsAndAmbiguityIsNotGuessed()
        {
            Put("Packages/manifest.json", "{\"dependencies\":{\"com.test.lib\":\"1.0.0\"}}");
            Put("Packages/packages-lock.json", "{\"dependencies\":{\"com.test.lib\":{\"version\":\"1.2.0\",\"source\":\"registry\"}}}");
            Package("Library/PackageCache/com.test.lib@1.0.0", "com.test.lib", "1.0.0");
            Package("Library/PackageCache/com.test.lib@1.2.0", "com.test.lib", "1.2.0");
            IncludeConfiguration config = new IncludeConfiguration(root);
            Assert.Equal("1.2.0", Resolver().Resolve(Path.Combine(root, "main"), "Packages/com.test.lib/a.hlsl", false, config).File!.Snapshot.Text);
            Package("Library/PackageCache/com.test.lib@duplicate", "com.test.lib", "1.2.0");
            IncludeResolution ambiguous = Resolver().Resolve(Path.Combine(root, "main"), "Packages/com.test.lib/a.hlsl", false, config);
            Assert.Null(ambiguous.File); Assert.Contains("Multiple", ambiguous.Problem);
        }
        [Fact]
        public void PackageMetadataOverlaysAndCacheMembershipParticipateInCapture()
        {
            string manifest = Put("Packages/manifest.json", "{\"dependencies\":{\"com.test.lib\":\"1.0.0\"}}");
            Package("Library/PackageCache/com.test.lib@1.0.0", "com.test.lib", "1.0.0");
            Package("Library/PackageCache/com.test.lib@2.0.0", "com.test.lib", "2.0.0");
            var provider = new WorkspaceFileProvider(documents);
            var capture = new DependencySnapshot(provider);
            var config = new IncludeConfiguration(root);
            var resolver = new IncludeResolver(provider);
            Assert.Equal("1.0.0", resolver.Resolve(Path.Combine(root, "main"), "Packages/com.test.lib/a.hlsl", false, config, capture).File!.Snapshot.Text);
            Assert.True(capture.IsCurrent());
            documents.Open(new Uri(manifest).AbsoluteUri, "json", "{\"dependencies\":{\"com.test.lib\":\"2.0.0\"}}", 1);
            Assert.False(capture.IsCurrent());
            var overlay = new DependencySnapshot(provider);
            Assert.Equal("2.0.0", resolver.Resolve(Path.Combine(root, "main"), "Packages/com.test.lib/a.hlsl", false, config, overlay).File!.Snapshot.Text);
            Assert.True(overlay.IsCurrent());
            Package("Library/PackageCache/com.test.lib@duplicate", "com.test.lib", "2.0.0");
            Assert.False(overlay.IsCurrent());
            Assert.Contains(Path.GetFullPath(manifest), overlay.Paths);
        }
        [Fact]
        public void ExactVersionedPackageDirectoryUsesVerifiedPhysicalIdentity()
        {
            Package("Packages/com.test.lib@1.2.0", "com.test.lib", "1.2.0");
            Package("Packages/com.test.lib@2.0.0", "com.test.lib", "2.0.0");
            var config = new IncludeConfiguration(root);
            var provider = new WorkspaceFileProvider(new DocumentStore());
            var capture = new DependencySnapshot(provider);
            var resolver = new IncludeResolver(provider);
            Assert.Equal("1.2.0", resolver.Resolve(Path.Combine(root, "main"), "Packages/com.test.lib@1.2.0/a.hlsl", false, config, capture).File!.Snapshot.Text);
            Assert.Null(resolver.Resolve(Path.Combine(root, "main"), "Packages/com.test.lib@1.2.0/../com.test.lib@2.0.0/a.hlsl", false, config).File);
            Assert.Null(resolver.Resolve(Path.Combine(root, "main"), "Packages/com.test.lib@3.0.0/a.hlsl", false, config).File);
            Package("Packages/com.test.lib@1.2.0", "wrong.name", "1.2.0");
            Assert.False(capture.IsCurrent());
            Assert.Null(resolver.Resolve(Path.Combine(root, "main"), "Packages/com.test.lib@1.2.0/a.hlsl", false, config).File);
            Package("Packages/com.test.lib@1.2.0", "com.test.lib", "2.0.0");
            Assert.Null(resolver.Resolve(Path.Combine(root, "main"), "Packages/com.test.lib@1.2.0/a.hlsl", false, config).File);
        }
        [Fact]
        public void EmbeddedAndLocalPackagesAreVerifiedByName()
        {
            Package("Packages/com.test.lib", "com.test.lib", "embedded");
            IncludeConfiguration config = new IncludeConfiguration(root);
            Assert.Equal("embedded", Resolver().Resolve(Path.Combine(root, "main"), "Packages/com.test.lib/a.hlsl", false, config).File!.Snapshot.Text);
            Directory.Delete(Path.Combine(root, "Packages", "com.test.lib"), true);
            Put("Packages/manifest.json", "{\"dependencies\":{\"com.test.lib\":\"file:../LocalLib\"}}");
            Package("LocalLib", "com.test.lib", "local");
            Assert.Equal("local", Resolver().Resolve(Path.Combine(root, "main"), "Packages/com.test.lib/a.hlsl", false, config).File!.Snapshot.Text);
            Assert.Null(Resolver().Resolve(Path.Combine(root, "main"), "Packages/com.test.lib/../../outside.hlsl", false, config).File);
        }
        [Fact]
        public void ConfigurationParsingReturnsErrorsWithoutMutatingAnExistingConfiguration()
        {
            using JsonDocument invalid = JsonDocument.Parse("{\"projectRoot\":42}");
            Assert.False(IncludeConfiguration.TryParse(invalid.RootElement, out var rejected, out var problem));
            Assert.Null(rejected); Assert.NotNull(problem);
            using JsonDocument valid = JsonDocument.Parse("{\"projectRoot\":\"" + JsonEncodedText.Encode(root) + "\",\"includeDirectories\":[]}");
            Assert.True(IncludeConfiguration.TryParse(valid.RootElement, out var accepted, out _));
            Assert.Equal(root, accepted!.ProjectRoot);
        }
        [Fact]
        public void MalformedMetadataAndOversizedFilesHaveExplicitFailures()
        {
            Put("Packages/manifest.json", "not json");
            IncludeResolution result = Resolver().Resolve(Path.Combine(root, "main"), "Packages/com.test.lib/a.hlsl", false, new IncludeConfiguration(root));
            Assert.Null(result.File); Assert.NotNull(result.Problem);
            string path = Put("large.hlsl", "12345");
            Assert.Throws<WorkspaceResourceLimitException>(() => new WorkspaceFileProvider(documents, 4).Read(path));
        }
        [Fact]
        public void EmbeddedLockMappingOverridesManifestAndSupportsTransitivePackage()
        {
            Put("Packages/manifest.json", "{\"dependencies\":{\"com.test.lib\":\"file://../../wrong\"}}");
            Put("Packages/packages-lock.json", "{\"dependencies\":{\"com.test.lib\":{\"source\":\"embedded\",\"version\":\"file:com.test.lib@1.0.0\"},\"com.test.core\":{\"source\":\"embedded\",\"version\":\"file:com.test.core@2.0.0\"}}}");
            Package("Packages/com.test.lib@1.0.0", "com.test.lib", "1.0.0");
            Package("Packages/com.test.core@2.0.0", "com.test.core", "2.0.0");
            var config = new IncludeConfiguration(root);
            Assert.Equal("1.0.0", Resolver().Resolve(Path.Combine(root, "main"), "Packages/com.test.lib/a.hlsl", false, config).File!.Snapshot.Text);
            Assert.Equal("2.0.0", Resolver().Resolve(Path.Combine(root, "main"), "Packages/com.test.core/a.hlsl", false, config).File!.Snapshot.Text);
            Package("Packages/com.test.lib", "com.test.lib", "3.0.0");
            Assert.Equal("3.0.0", Resolver().Resolve(Path.Combine(root, "main"), "Packages/com.test.lib/a.hlsl", false, config).File!.Snapshot.Text);
        }
        [Theory]
        [InlineData("file:../escape")]
        [InlineData("file:/absolute")]
        [InlineData("file://server/share")]
        [InlineData("file:C:/absolute")]
        [InlineData("file:.")]
        [InlineData("file:missing")]
        [InlineData("1.0.0")]
        public void InvalidEmbeddedMappingFailsClosedDespiteValidManifest(string mapping)
        {
            Put("Packages/manifest.json", "{\"dependencies\":{\"com.test.lib\":\"file:valid\"}}");
            Package("Packages/valid", "com.test.lib", "1.0.0");
            Put("Packages/packages-lock.json", JsonSerializer.Serialize(new { dependencies = new System.Collections.Generic.Dictionary<string, object> { ["com.test.lib"] = new { source = "embedded", version = mapping } } }));
            Assert.Null(Resolver().Resolve(Path.Combine(root, "main"), "Packages/com.test.lib/a.hlsl", false, new IncludeConfiguration(root)).File);
        }
        [Fact]
        public void EmbeddedIdentityAndMissingMembershipAndContentAreFreshDependencies()
        {
            Put("Packages/manifest.json", "{\"dependencies\":{}}");
            Put("Packages/packages-lock.json", "{\"dependencies\":{\"com.test.core\":{\"source\":\"embedded\",\"version\":\"file:core\"}}}");
            var provider = new WorkspaceFileProvider(documents); var config = new IncludeConfiguration(root);
            var missing = new DependencySnapshot(provider);
            Assert.Null(new IncludeResolver(provider).Resolve(Path.Combine(root, "main"), "Packages/com.test.core/a.hlsl", false, config, missing).File);
            Package("Packages/core", "wrong.name", "1.0.0");
            Assert.False(missing.IsCurrent());
            Assert.Null(Resolver().Resolve(Path.Combine(root, "main"), "Packages/com.test.core/a.hlsl", false, config).File);
            Package("Packages/core", "com.test.core", "1.0.0");
            var captured = new DependencySnapshot(provider);
            Assert.NotNull(new IncludeResolver(provider).Resolve(Path.Combine(root, "main"), "Packages/com.test.core/a.hlsl", false, config, captured).File);
            Assert.True(captured.IsCurrent());
            Put("Packages/core/a.hlsl", "changed"); Assert.False(captured.IsCurrent());
            var metadata = new DependencySnapshot(provider);
            new IncludeResolver(provider).Resolve(Path.Combine(root, "main"), "Packages/com.test.core/a.hlsl", false, config, metadata);
            Put("Packages/core/package.json", "{\"name\":\"wrong\",\"version\":\"1.0.0\"}"); Assert.False(metadata.IsCurrent());
            Package("Packages/core", "com.test.core", "1.0.0");
            var mapping = new DependencySnapshot(provider);
            new IncludeResolver(provider).Resolve(Path.Combine(root, "main"), "Packages/com.test.core/a.hlsl", false, config, mapping);
            Put("Packages/packages-lock.json", "{\"dependencies\":{}}"); Assert.False(mapping.IsCurrent());
        }
        [Fact]
        public void PackageMetadataJsonIsParsedOncePerDependencySnapshot()
        {
            Put("Packages/manifest.json", "{\"dependencies\":{\"com.test.core\":\"1.0.0\"}}");
            Put("Packages/packages-lock.json", "{\"dependencies\":{\"com.test.core\":{\"source\":\"embedded\",\"version\":\"file:core\"}}}");
            Package("Packages/core", "com.test.core", "1.0.0");
            for (int i = 0; i < 20; i++) { Put("Packages/core/f" + i + ".hlsl", "file-" + i); }
            var provider = new WorkspaceFileProvider(documents);
            var config = new IncludeConfiguration(root);
            var snapshot = new DependencySnapshot(provider);
            var resolver = new IncludeResolver(provider);
            for (int i = 0; i < 20; i++)
            {
                var res = resolver.Resolve(Path.Combine(root, "main"), "Packages/com.test.core/f" + i + ".hlsl", false, config, snapshot);
                Assert.NotNull(res.File);
                Assert.Equal("file-" + i, res.File!.Snapshot.Text);
            }
            // manifest.json, packages-lock.json, and Packages/core/package.json parsed exactly once each.
            Assert.Equal(3, snapshot.PackageMetadataJsonParseCount);
            Assert.True(snapshot.IsCurrent());
            Put("Packages/core/package.json", "{\"name\":\"com.other\",\"version\":\"1.0.0\"}");
            Assert.False(snapshot.IsCurrent());
            var next = new DependencySnapshot(provider);
            Assert.Null(resolver.Resolve(Path.Combine(root, "main"), "Packages/com.test.core/f0.hlsl", false, config, next).File);
        }
        [Fact]
        public void SupportsFileDoubleSlashLocalPackagesAndSemVerPrereleaseVersions()
        {
            Put("Packages/manifest.json", "{\"dependencies\":{\"com.test.local\":\"file://../LocalPkg\",\"com.test.pre\":\"1.0.0-exp.4\"}}");
            Put("Packages/packages-lock.json", "{\"dependencies\":{\"com.test.local\":{\"source\":\"local\",\"version\":\"file:../LocalPkg\"},\"com.test.pre\":{\"source\":\"registry\",\"version\":\"1.0.0-exp.4\"}}}");
            Package("LocalPkg", "com.test.local", "1.0.0");
            Package("Library/PackageCache/com.test.pre@1.0.0-exp.4", "com.test.pre", "1.0.0-exp.4");
            Package("Packages/com.test.ver@2.2.4-preview.1", "com.test.ver", "2.2.4-preview.1");
            var config = new IncludeConfiguration(root);
            Assert.Equal("1.0.0", Resolver().Resolve(Path.Combine(root, "main"), "Packages/com.test.local/a.hlsl", false, config).File!.Snapshot.Text);
            Assert.Equal("1.0.0-exp.4", Resolver().Resolve(Path.Combine(root, "main"), "Packages/com.test.pre/a.hlsl", false, config).File!.Snapshot.Text);
            Assert.Equal("2.2.4-preview.1", Resolver().Resolve(Path.Combine(root, "main"), "Packages/com.test.ver@2.2.4-preview.1/a.hlsl", false, config).File!.Snapshot.Text);
            // UNC-style host paths after file:// remain rejected for local packages.
            Put("Packages/manifest.json", "{\"dependencies\":{\"com.test.unc\":\"file://server/share\"}}");
            Put("Packages/packages-lock.json", "{\"dependencies\":{}}");
            Assert.Null(Resolver().Resolve(Path.Combine(root, "main"), "Packages/com.test.unc/a.hlsl", false, config).File);
            Assert.False(IncludeResolver.IsSupportedPackageVersion("https://github.com/org/repo.git"));
            Assert.False(IncludeResolver.IsSupportedPackageVersion("deadbeef"));
            Assert.True(IncludeResolver.IsSupportedPackageVersion("3.30.2-xd.2+build.7"));
        }
        public void Dispose() { if (Directory.Exists(root)) { Directory.Delete(root, true); } }
    }
}
