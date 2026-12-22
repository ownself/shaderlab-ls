using System;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Syntax;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class EntryDependencyTests
    {
        [Fact]
        public void SharedDependencyDeletionAndRecreationInvalidateCapturedEntries()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-shared-delete-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "dependency.hlsl"); File.WriteAllText(header, "float target;");
                string uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
                string text = "Shader \"T\" { HLSLINCLUDE\n#include \"dependency.hlsl\"\nfloat helper(){return target;}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a(){return target;}\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b(){return target;}\nENDHLSL\n} } }";
                var documents = new DocumentStore(); documents.Open(uri, "shaderlab", text, 1);
                var provider = new WorkspaceFileProvider(documents); var configuration = new IncludeConfiguration(root); var registrations = new EntryDependencyStore();
                DocumentAnalysis Capture()
                {
                    var analysis = new DocumentAnalysis(documents.Get(uri)!);
                    var capture = EntryDependencies.Capture(analysis, provider, configuration, CancellationToken.None);
                    registrations.Register(uri, capture.Snapshot, configuration); Assert.Equal(2, analysis.RoutedEntries.Count); return analysis;
                }
                int offset = text.IndexOf("return target", StringComparison.Ordinal) + "return ".Length;
                var first = Capture(); Assert.Single(ShaderLab.LanguageServer.Features.HlslFeatureProvider.Definitions(first, offset));
                File.Delete(header); Assert.False(registrations.IsCurrent(uri, configuration));
                var missing = Capture(); Assert.Empty(ShaderLab.LanguageServer.Features.HlslFeatureProvider.Definitions(missing, offset));
                Assert.True(registrations.IsCurrent(uri, configuration));
                File.WriteAllText(header, "\nint target;"); Assert.False(registrations.IsCurrent(uri, configuration));
                var restored = Capture(); var definition = Assert.Single(ShaderLab.LanguageServer.Features.HlslFeatureProvider.Definitions(restored, offset));
                Assert.Equal(1, definition.Range.Start.Line);
                Assert.Contains("int target", ShaderLab.LanguageServer.Features.HlslFeatureProvider.Hover(restored, offset)!.Contents.Value);
                Assert.True(registrations.IsCurrent(uri, configuration));
                foreach (string marker in new[] { "float a(){return ", "float b(){return " })
                {
                    int use = text.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
                    var original = Assert.Single(ShaderLab.LanguageServer.Features.HlslFeatureProvider.Definitions(first, use));
                    Assert.Equal(new Uri(header).AbsoluteUri, original.Uri); Assert.Equal(0, original.Range.Start.Line);
                    Assert.Empty(ShaderLab.LanguageServer.Features.HlslFeatureProvider.Definitions(missing, use));
                    var current = Assert.Single(ShaderLab.LanguageServer.Features.HlslFeatureProvider.Definitions(restored, use));
                    Assert.Equal(new Uri(header).AbsoluteUri, current.Uri); Assert.Equal(1, current.Range.Start.Line);
                    Assert.Contains("int target", ShaderLab.LanguageServer.Features.HlslFeatureProvider.Hover(restored, use)!.Contents.Value);
                }
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public void SharedDependencySearchRootChangeDoesNotReuseOldDefinitions()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-shared-config-" + Guid.NewGuid().ToString("N"));
            string firstRoot = Path.Combine(root, "first"), secondRoot = Path.Combine(root, "second"); Directory.CreateDirectory(firstRoot); Directory.CreateDirectory(secondRoot);
            try
            {
                File.WriteAllText(Path.Combine(firstRoot, "dependency.hlsl"), "float target;");
                File.WriteAllText(Path.Combine(secondRoot, "dependency.hlsl"), "\nint target;");
                string uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
                string text = "Shader \"T\" { HLSLINCLUDE\n#include \"dependency.hlsl\"\nfloat helper(){return target;}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} } }";
                var documents = new DocumentStore(); documents.Open(uri, "shaderlab", text, 1); var provider = new WorkspaceFileProvider(documents);
                var firstConfiguration = new IncludeConfiguration(root, new[] { firstRoot }); var secondConfiguration = new IncludeConfiguration(root, new[] { secondRoot });
                var analysis = new DocumentAnalysis(documents.Get(uri)!); var capture = EntryDependencies.Capture(analysis, provider, firstConfiguration, CancellationToken.None);
                var registrations = new EntryDependencyStore(); registrations.Register(uri, capture.Snapshot, firstConfiguration);
                Assert.False(registrations.IsCurrent(uri, secondConfiguration));
                int offset = text.IndexOf("return target", StringComparison.Ordinal) + "return ".Length;
                var first = Assert.Single(ShaderLab.LanguageServer.Features.HlslFeatureProvider.Definitions(analysis, offset));
                var replacement = new DocumentAnalysis(documents.Get(uri)!); EntryDependencies.Capture(replacement, provider, secondConfiguration, CancellationToken.None);
                var second = Assert.Single(ShaderLab.LanguageServer.Features.HlslFeatureProvider.Definitions(replacement, offset));
                Assert.Equal(new Uri(Path.Combine(firstRoot, "dependency.hlsl")).AbsoluteUri, first.Uri);
                Assert.Equal(new Uri(Path.Combine(secondRoot, "dependency.hlsl")).AbsoluteUri, second.Uri); Assert.Equal(1, second.Range.Start.Line);
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public void CanceledMultiEntryCapturePublishesNoPartialAttachmentsAndRetryIsUnique()
        {
            string text = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
            var store = new DocumentStore(); string uri = new Uri(Path.Combine(Path.GetTempPath(), "cancel.shader")).AbsoluteUri;
            store.Open(uri, "shaderlab", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
            var provider = new WorkspaceFileProvider(store); var configuration = new IncludeConfiguration(Path.GetTempPath());
            using var cancellation = new CancellationTokenSource(); int prepared = 0;
            Assert.Throws<OperationCanceledException>(() => EntryDependencies.CaptureCore(analysis, provider, configuration, cancellation.Token, count => { prepared++; cancellation.Cancel(); }));
            Assert.Equal(1, prepared); Assert.Empty(analysis.RoutedEntries); Assert.Empty(analysis.GuardedEntries); Assert.Empty(analysis.Composed);
            EntryDependencies.Capture(analysis, provider, configuration, CancellationToken.None);
            Assert.Equal(2, analysis.RoutedEntries.Count); Assert.Equal(2, analysis.GuardedEntries.Count);
            Assert.Equal(2, analysis.RoutedEntries.Select(e => e.Span).Distinct().Count());
        }
        [Fact]
        public async System.Threading.Tasks.Task DependencySnapshotAllowsConcurrentFreshnessChecksAndReadSetGrowth()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-snapshot-concurrency-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                var paths = Enumerable.Range(0, 40).Select(i => Path.Combine(root, i + ".hlsl")).ToArray();
                foreach (string path in paths) { File.WriteAllText(path, "float value;"); }
                var snapshot = new DependencySnapshot(new WorkspaceFileProvider(new DocumentStore()));
                snapshot.Read(paths[0]);
                var reader = System.Threading.Tasks.Task.Run(() => { for (int i = 0; i < 80; i++) { Assert.True(snapshot.IsCurrent()); } });
                var writer = System.Threading.Tasks.Task.Run(() => { foreach (string path in paths.Skip(1)) { Assert.NotNull(snapshot.Read(path)); } });
                await System.Threading.Tasks.Task.WhenAll(reader, writer);
                Assert.Equal(40, snapshot.Paths.Count);
                File.WriteAllText(paths[39], "float changed;"); Assert.False(snapshot.IsCurrent());
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public void SharedSegmentsAreOrderedScopedAndFamilyIsolated()
        {
            string text = "Shader \"X\" { HLSLINCLUDE\nfloat outer;\nENDHLSL\n SubShader { HLSLINCLUDE\nfloat inner;\nENDHLSL\n CGINCLUDE\nfloat cg;\nENDCG\n Pass { HLSLPROGRAM\nfloat first;\nENDHLSL\n } Pass { HLSLPROGRAM\nfloat second;\nENDHLSL\n } Pass { CGPROGRAM\nfloat third;\nENDCG\n } } SubShader { Pass { HLSLPROGRAM\nfloat fourth;\nENDHLSL\n } } }";
            var plans = HlslEntryPlan.Create(ShaderLabParser.Parse(new TextSnapshot(text, 1)).Root);
            Assert.Equal(4, plans.Count);
            Assert.Equal(new[] { 3, 3, 2, 2 }, plans.Select(p => p.Segments.Count));
            Assert.Same(plans[0].Segments[0], plans[1].Segments[0]);
            Assert.Same(plans[0].Segments[1], plans[1].Segments[1]);
            Assert.NotSame(plans[0].Program, plans[1].Program);
            Assert.DoesNotContain(plans[0].Segments[1], plans[3].Segments);
            Assert.All(plans, p => Assert.Same(p.Program, p.Segments.Last()));
        }
        [Fact]
        public void SharedMacrosResolveIncludePathsAndIncludedDefinitionsAffectProgram()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-compose-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string dependency = Path.Combine(root, "common.hlsl"); File.WriteAllText(dependency, "#define VALUE 7\nfloat external;");
                string uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
                var store = new DocumentStore();
                var shared = ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new TextSnapshot("#define PATH \"common.hlsl\"", 1));
                var body = ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new TextSnapshot("#include PATH\nfloat local = VALUE;", 1));
                var result = PreprocessedEntry.Build(new[] { shared, body }, uri, new WorkspaceFileProvider(store), new IncludeConfiguration(root));
                Assert.Empty(result.Limitations);
                Assert.Equal("float external ; float local = 7 ;", string.Join(" ", result.Tokens.Select(t => t.Text)));
                Assert.Equal(new Uri(dependency).AbsoluteUri, result.Tokens.First().Uri);
                Assert.True(result.Dependencies.IsCurrent());
                File.WriteAllText(dependency, "#define VALUE 8"); Assert.False(result.Dependencies.IsCurrent());
                var isolated = PreprocessedEntry.Build(new[] { body }, uri, new WorkspaceFileProvider(store), new IncludeConfiguration(root));
                Assert.NotEmpty(isolated.Limitations);
                var conditional = ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(new TextSnapshot("#if UNKNOWN\n#include PATH\n#endif", 1));
                var alternatives = PreprocessedEntry.Build(new[] { shared, conditional }, uri, new WorkspaceFileProvider(store), new IncludeConfiguration(root));
                Assert.Empty(alternatives.Limitations); Assert.Equal(2, alternatives.Candidates.Count);
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public void DependencyCaptureDetectsOverlayChangesCloseAndMissingFileCreation()
        {
            string directory = Path.Combine(Path.GetTempPath(), "shaderlab-deps-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                string path = Path.Combine(directory, "a.hlsl"); string uri = new Uri(path).AbsoluteUri;
                DocumentStore documents = new DocumentStore();
                WorkspaceFileProvider provider = new WorkspaceFileProvider(documents);
                File.WriteAllText(path, "disk");
                documents.Open(uri, "hlsl", "overlay", 1);
                DependencySnapshot capture = new DependencySnapshot(provider);
                Assert.Equal("overlay", capture.Read(path)!.Snapshot.Text); Assert.True(capture.IsCurrent());
                documents.Close(uri); Assert.False(capture.IsCurrent());
                Assert.Equal("overlay", capture.Read(path)!.Snapshot.Text);
                DependencySnapshot disk = new DependencySnapshot(provider); disk.Read(path);
                Assert.True(disk.IsCurrent());
                EntryDependencyStore registry = new EntryDependencyStore(); object configuration = new object();
                registry.Register("entry-A", disk, configuration);
                Assert.Contains("entry-A", registry.AffectedBy(path));
                Assert.True(registry.IsCurrent("entry-A", configuration));
                Assert.False(registry.IsCurrent("entry-A", new object()));
                File.WriteAllText(path, "edited"); Assert.False(disk.IsCurrent());
                Assert.Contains("entry-A", registry.CaptureStale(configuration));
                registry.Remove("entry-A"); Assert.Empty(registry.AffectedBy(path));
                string missing = Path.Combine(directory, "missing.hlsl");
                DependencySnapshot absent = new DependencySnapshot(provider); Assert.Null(absent.Read(missing));
                Assert.True(absent.IsCurrent()); File.WriteAllText(missing, "new"); Assert.False(absent.IsCurrent());
                DependencySnapshot limited = new DependencySnapshot(provider, 1, 2);
                Assert.Throws<WorkspaceResourceLimitException>(() => limited.Read(path));
                Assert.Throws<OperationCanceledException>(() => capture.IsCurrent(new CancellationToken(true)));
            }
            finally { Directory.Delete(directory, true); }
        }
        [Fact]
        public void PrunedPlatformDeadBranchIncludeDoesNotReportIncompletePreprocessing()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-dead-branch-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string uri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri;
                string text = "#if defined(SHADER_API_XBOXONE)\n#include \"missing_console_sdk.hlsl\"\n#endif\nfloat ok() { return 1; }\n";
                var documents = new DocumentStore();
                documents.Open(uri, "hlsl", text, 1);
                var provider = new WorkspaceFileProvider(documents);
                var d3d11 = new IncludeConfiguration(root, analysisProfile: AnalysisProfile.D3D11, analysisVariant: EditorAnalysisVariant.Editor);
                var accepted = EntryDependencies.Capture(new DocumentAnalysis(documents.Get(uri)!), provider, d3d11, CancellationToken.None);
                Assert.Empty(accepted.Limitations);
                // Switching to an active missing include still reports limitations.
                documents.Change(uri, 2, new[] { new DocumentChange("#if defined(SHADER_API_D3D11)\n#include \"missing_console_sdk.hlsl\"\n#endif\nfloat ok() { return 1; }\n") });
                var activeMissing = EntryDependencies.Capture(new DocumentAnalysis(documents.Get(uri)!), provider, d3d11, CancellationToken.None);
                Assert.NotEmpty(activeMissing.Limitations);
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
