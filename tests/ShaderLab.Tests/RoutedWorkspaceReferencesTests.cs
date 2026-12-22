using System;
using System.IO;
using System.Linq;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class RoutedWorkspaceReferencesTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "shader-routed-index-" + Guid.NewGuid());
        public RoutedWorkspaceReferencesTests() { Directory.CreateDirectory(root); }
        public void Dispose() { Directory.Delete(root, true); }
        private string Write(string name, string text) { string path = Path.Combine(root, name); File.WriteAllText(path, text); return new Uri(path).AbsoluteUri; }
        private static string Program(string body) => "Shader \"X\" { SubShader { Pass { HLSLPROGRAM\n" + body + "\nENDHLSL\n} } }";
        private WorkspaceReferenceIndex Build()
        {
            var index = new WorkspaceReferenceIndex(new WorkspaceFileProvider(new DocumentStore()),
                new WorkspaceIndexConfiguration(new WorkspaceIndexScope(new[] { root }, Array.Empty<string>()), Array.Empty<string>()),
                new IncludeConfiguration(root));
            int steps = 0; while (index.Step(default)) { Assert.True(++steps < 10000); }
            Assert.True(index.Completed); return index;
        }
        [Fact]
        public void AutomaticUnityRootNeverRoutesForeignProjectAssetsIncludes()
        {
            string a = Path.Combine(root, "A"), b = Path.Combine(root, "B");
            foreach (string project in new[] { a, b })
            {
                Directory.CreateDirectory(Path.Combine(project, "Assets")); Directory.CreateDirectory(Path.Combine(project, "Packages"));
                Directory.CreateDirectory(Path.Combine(project, "ProjectSettings"));
                File.WriteAllText(Path.Combine(project, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 2022.3.17f1");
                File.WriteAllText(Path.Combine(project, "Assets", "shared.hlsl"), "float sharedValue;");
                File.WriteAllText(Path.Combine(project, "Assets", "main.shader"), Program("#include \"Assets/shared.hlsl\"\nfloat f(){return sharedValue;}"));
            }
            string headerUri = new Uri(Path.Combine(a, "Assets", "shared.hlsl")).AbsoluteUri;
            var config = new WorkspaceIndexConfiguration(new WorkspaceIndexScope(new[] { a, b }, Array.Empty<string>()), Array.Empty<string>());
            using var automatic = new WorkspaceReferenceIndex(new WorkspaceFileProvider(new DocumentStore()), config, new IncludeConfiguration(a), a);
            while (automatic.Step(default)) { }
            var result = automatic.Query(headerUri, 7, false, default);
            Assert.Single(result.References);
            Assert.All(result.References, reference => Assert.StartsWith(new Uri(a + Path.DirectorySeparatorChar).AbsoluteUri, reference.Uri));
            Assert.Equal(ReferenceQueryState.Partial, result.State);
            using var explicitIndex = new WorkspaceReferenceIndex(new WorkspaceFileProvider(new DocumentStore()), config, new IncludeConfiguration(a));
            while (explicitIndex.Step(default)) { }
            Assert.Equal(2, explicitIndex.Query(headerUri, 7, false, default).References.Count);
        }
        [Fact]
        public void TwoUnopenedShaderConsumersConfirmCommonDeclarationWithoutSameNameOrLocalUnion()
        {
            const string header = "float sharedValue;\n"; string headerUri = Write("shared.hlsl", header);
            string a = Write("a.shader", Program("#include \"shared.hlsl\"\nfloat f(){return sharedValue;}"));
            string b = Write("b.shader", Program("#include \"shared.hlsl\"\nfloat g(){float sharedValue=1; return sharedValue;}\nfloat h(){return sharedValue;}"));
            Write("unrelated.shader", Program("float sharedValue; float x(){return sharedValue;}"));
            using var index = Build();
            var result = index.Query(headerUri, header.IndexOf("sharedValue", StringComparison.Ordinal), true, default);
            Assert.Equal(ReferenceQueryState.Complete, result.State);
            Assert.Equal(3, result.References.Count);
            Assert.Single(result.References, r => r.Uri == a); Assert.Single(result.References, r => r.Uri == b);
            Assert.Single(result.References, r => r.IsDeclaration);
            Assert.Equal(2, index.Query(headerUri, 7, false, default).References.Count);
            Assert.All(result.References, r => Assert.False(r.IsEditable));
            Assert.Equal(ReferenceQueryState.UnresolvedTarget, index.Query(headerUri, 0, true, default).State);
            Write("late.shader", Program("#include \"shared.hlsl\"\nfloat z(){return sharedValue;}"));
            Assert.Equal(ReferenceQueryState.Stale, index.Query(headerUri, 7, true, default).State);
        }
        [Fact]
        public void UnknownConditionalConsumerVetoesCompleteWithoutLosingKnownReferences()
        {
            string uri = Write("header.hlsl", "float shared;\n");
            Write("known.shader", Program("#include \"header.hlsl\"\nfloat f(){return shared;}"));
            Write("unknown.shader", Program("#include \"header.hlsl\"\n#if MAYBE\nfloat g(){return shared;}\n#endif"));
            using var index = Build();
            var result = index.Query(uri, 7, false, default);
            Assert.Equal(ReferenceQueryState.Partial, result.State);
            Assert.True(result.Gaps.HasFlag(IndexCoverageGap.Unsupported));
            Assert.Single(result.References);
        }
        [Fact]
        public void CancellationAndRetirementNeverExposeOldGenerationOrStagedPrefix()
        {
            string uri = Write("header.hlsl", "float shared;\n");
            Write("main.shader", Program("#include \"header.hlsl\"\nfloat f(){return shared;}"));
            var config = new WorkspaceIndexConfiguration(new WorkspaceIndexScope(new[] { root }, Array.Empty<string>()), Array.Empty<string>());
            using var staged = new WorkspaceReferenceIndex(new WorkspaceFileProvider(new DocumentStore()), config, new IncludeConfiguration(root));
            while (staged.SourceCount == 0) { Assert.True(staged.Step(default)); }
            Assert.Equal(ReferenceQueryState.Building, staged.Query(uri, 7, true, default).State);
            using var cancel = new System.Threading.CancellationTokenSource(); cancel.Cancel();
            Assert.Throws<OperationCanceledException>(() => staged.Step(cancel.Token));
            Assert.False(staged.Step(default));
            Assert.False(staged.Completed);
            Assert.Equal(0, staged.SourceCount); Assert.Null(staged.Source(uri));
            Assert.Empty(staged.Query(uri, 7, true, default).References);
            using var first = Build(); object oldGeneration = first.Generation; first.Dispose();
            using var replacement = Build(); Assert.NotSame(oldGeneration, replacement.Generation);
            Assert.Empty(first.Query(uri, 7, true, default).References);
            Assert.Equal(ReferenceQueryState.Complete, replacement.Query(uri, 7, true, default).State);
        }
        [Fact]
        public void SourceMutationAfterInventoryBeforeFinalizationIsNeverPublishedAsComplete()
        {
            string uri = Write("header.hlsl", "float shared;\n");
            Write("main.shader", Program("#include \"header.hlsl\"\nfloat f(){return shared;}"));
            using var staged = new WorkspaceReferenceIndex(new WorkspaceFileProvider(new DocumentStore()),
                new WorkspaceIndexConfiguration(new WorkspaceIndexScope(new[] { root }, Array.Empty<string>()), Array.Empty<string>()), new IncludeConfiguration(root));
            while (staged.SourceCount == 0) { Assert.True(staged.Step(default)); }
            File.WriteAllText(Path.Combine(root, "header.hlsl"), "float different;\n");
            while (staged.Step(default)) { }
            Assert.False(staged.Completed);
            Assert.Equal(0, staged.SourceCount); Assert.Null(staged.Source(uri));
            Assert.False(staged.Step(default));
            Assert.Empty(staged.Query(uri, 7, true, default).References);
        }
        [Fact]
        public void FailureAfterStagingConsumerReleasesSourcesAndDependencies()
        {
            Write("a.hlsl", "float a;");
            Write("b.hlsl", "#include \"a.hlsl\"\nfloat f(){return a;}");
            using var staged = new WorkspaceReferenceIndex(new WorkspaceFileProvider(new DocumentStore()),
                new WorkspaceIndexConfiguration(new WorkspaceIndexScope(new[] { root }, Array.Empty<string>()), Array.Empty<string>()), new IncludeConfiguration(root));
            while (staged.SourceCount < 2) { Assert.True(staged.Step(default)); }
            string uri = new Uri(Path.Combine(root, "a.hlsl")).AbsoluteUri;
            Assert.NotNull(staged.Source(uri));
            File.WriteAllText(Path.Combine(root, "a.hlsl"), "float changed;");
            while (staged.Step(default)) { }
            Assert.Equal(0, staged.SourceCount); Assert.Null(staged.Source(uri));
            Assert.False(staged.Step(default)); Assert.False(staged.Completed);
        }
        [Theory]
        [InlineData("static const int N=2; float values[N];")]
        [InlineData("static const int N=2; struct S { float values[N]; };")]
        [InlineData("static const int N=2; [numthreads(N,1,1)] void f(){}")]
        [InlineData("static const int N=2; float values[2];")]
        public void OpaqueReferenceBearingSyntaxCannotClaimCompleteEmptyReferences(string text)
        {
            string uri = Write("opaque.hlsl", text);
            using var index = Build();
            var result = index.Query(uri, text.IndexOf("N=", StringComparison.Ordinal), false, default);
            Assert.Equal(ReferenceQueryState.Partial, result.State);
            Assert.True(result.Gaps.HasFlag(IndexCoverageGap.Unsupported));
        }
        [Fact]
        public void ExternalHeaderIsNavigationOnlyAndConsumerRemainsInConfiguredScope()
        {
            string external = Path.Combine(Path.GetTempPath(), "shader-header-" + Guid.NewGuid() + ".hlsl");
            File.WriteAllText(external, "float externalValue;\n");
            try
            {
                string consumer = Write("external.shader", Program("#include \"" + ("../" + Path.GetFileName(external)) + "\"\nfloat f(){return externalValue;}"));
                using var index = Build();
                var result = index.Query(new Uri(external).AbsoluteUri, 8, true, default);
                Assert.Equal(2, result.References.Count);
                Assert.Contains(result.References, r => r.Uri == consumer && !r.IsDeclaration);
                Assert.All(result.References, r => Assert.False(r.IsEditable));
            }
            finally { File.Delete(external); }
        }
        [Fact]
        public void DualProgramMacrosSelectDistinctDeclarationsAndUnknownIncludeLeavesPartialResults()
        {
            string header = "#if defined(FIRST)\nfloat first;\n#else\nfloat second;\n#endif\n";
            string uri = Write("choice.hlsl", header);
            string shader = "Shader \"X\" { SubShader { Pass { HLSLPROGRAM\n#define FIRST 1\n#include \"choice.hlsl\"\nfloat f(){return first;}\nENDHLSL\n} Pass { HLSLPROGRAM\n#undef FIRST\n#include \"choice.hlsl\"\nfloat g(){return second;}\nENDHLSL\n} } }";
            string consumer = Write("both.shader", shader);
            Write("missing.shader", Program("#include \"missing.hlsl\"\nfloat q;"));
            using var index = Build();
            var first = index.Query(uri, header.IndexOf("first", StringComparison.Ordinal), false, default);
            var second = index.Query(uri, header.IndexOf("second", StringComparison.Ordinal), false, default);
            Assert.Single(first.References); Assert.Single(second.References);
            Assert.Equal(shader.IndexOf("return first", StringComparison.Ordinal) + 7, first.References[0].Span.Start);
            Assert.Equal(consumer, first.References[0].Uri);
            Assert.NotEqual(first.References[0].Span, second.References[0].Span);
            Assert.True(first.Gaps.HasFlag(IndexCoverageGap.UnknownDependency));
            File.WriteAllText(Path.Combine(root, "choice.hlsl"), header + "float later;\n");
            Assert.Empty(index.Query(uri, header.IndexOf("first", StringComparison.Ordinal), false, default).References);
        }
    }
}
