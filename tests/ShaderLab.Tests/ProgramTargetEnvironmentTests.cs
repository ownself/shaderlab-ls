using System;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Preprocessing;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class ProgramTargetEnvironmentTests
    {
        private static GuardedPreprocessingResult Run(string text) => GuardedEntry.Build(HlslSource.FromDocument(new TextSnapshot(text, 1)),
            "file:///synthetic.hlsl", new WorkspaceFileProvider(new DocumentStore()), new IncludeConfiguration(Path.GetTempPath())).Preprocessing;
        [Theory]
        [InlineData("#pragma target 4.5\n")]
        [InlineData("#pragma target 4.5 // comment\n#pragma target 4.5\n")]
        [InlineData("/* #pragma target 2.0 */\n#pragma target /* comment */ 4.5\n")]
        public void UnambiguousTargetPrunesDotsErrorWithoutClosingVariant(string pragma)
        {
            var result = Run(pragma + "#if defined(DOTS_INSTANCING_ON) && SHADER_TARGET < 45\n#error body\n#endif\nfloat f(){return 1;}\n");
            Assert.Equal(GuardedAnalysisStatus.Accepted, result.Status);
            Assert.Empty(result.Macros.Get("DOTS_INSTANCING_ON"));
            var definition = Assert.Single(result.Macros.Get("SHADER_TARGET")).Definition!;
            Assert.False(definition.Name.HasPhysicalSource);
            Assert.Equal("45", Assert.Single(definition.Replacement).Text);
        }
        [Theory]
        [InlineData("")]
        [InlineData("#pragma target 4.5\n#pragma target 3.0\n")]
        [InlineData("#if FLAG\n#pragma target 4.5\n#endif\n")]
        [InlineData("#pragma target 4.5 DOTS_INSTANCING_ON\n")]
        [InlineData("#pragma target 4.5\n#pragma require integers\n")]
        [InlineData("#pragma target 4.5\n#pragma geometry geom\n")]
        [InlineData("#pragma target 4.5\n#pragma hull hull\n")]
        [InlineData("#pragma target 4.5\n#pragma domain domain\n")]
        [InlineData("#pragma target 4.5\n#pragma surface surf Standard\n")]
        [InlineData("#pragma target 4.5\n#include_with_pragmas \"missing.hlsl\"\n")]
        [InlineData("#pragma target \\\n4.5\n")]
        public void AmbiguousTargetRemainsUnseeded(string pragma)
        { Assert.Empty(Run(pragma).Macros.Get("SHADER_TARGET")); }
        [Fact]
        public void SourceRedefineAndUndefOverrideNonphysicalTarget()
        {
            Assert.Equal(GuardedAnalysisStatus.Accepted, Run("#pragma target 4.5\n#define SHADER_TARGET 30\n#if SHADER_TARGET != 30\n#error bad\n#endif\n#undef SHADER_TARGET\n#ifdef SHADER_TARGET\n#error bad\n#endif\n").Status);
        }
        [Theory]
        [InlineData("#pragma instancing_options procedural:Setup\n", GuardedAnalysisStatus.Unsupported)]
        [InlineData("", GuardedAnalysisStatus.ConditionalFailure)]
        [InlineData("#define UNITY_INSTANCING_PROCEDURAL_FUNC Setup\n", GuardedAnalysisStatus.Accepted)]
        public void ProceduralDeclarationDoesNotSelectVariantOrInventFunctionMacro(string prefix, GuardedAnalysisStatus expected)
        {
            var result = Run("#pragma target 4.5\n" + prefix + "#if defined(PROCEDURAL_INSTANCING_ON) && !defined(UNITY_INSTANCING_PROCEDURAL_FUNC)\n#error missing function\n#endif\n");
            Assert.Equal(expected, result.Status);
            Assert.Empty(result.Macros.Get("PROCEDURAL_INSTANCING_ON"));
        }
        [Fact]
        public void SharedSegmentsKeepProgramTargetAndPhysicalOffsetsIsolated()
        {
            string text = "Shader \"X\" { HLSLINCLUDE\n#if SHADER_TARGET < 45\n#error low\n#endif\nfloat shared(){return 1;}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\n#pragma target 4.5\nfloat a(){return shared();}\nENDHLSL\n} Pass { HLSLPROGRAM\n#pragma target 3.0\nfloat b(){return shared();}\nENDHLSL\n} } }";
            var doc = new SourceDocument("file:///target.shader", "shaderlab", new TextSnapshot(text, 1));
            var analysis = new DocumentAnalysis(doc);
            Assert.Equal(2, analysis.EntryPlans.Count);
            var results = analysis.EntryPlans.Select(p => GuardedEntry.BuildSegments(p.Segments.Select(s => HlslSource.FromEmbedded(doc.Snapshot, s)), doc.Uri,
                new WorkspaceFileProvider(new DocumentStore()), new IncludeConfiguration(Path.GetTempPath())).Preprocessing).ToArray();
            Assert.Equal(GuardedAnalysisStatus.Accepted, results[0].Status);
            Assert.Equal(GuardedAnalysisStatus.ConditionalFailure, results[1].Status);
            Assert.Equal(text.IndexOf("#error", StringComparison.Ordinal), Assert.Single(results[1].Failures).Span.Start);
            Assert.NotSame(analysis.EntryPlans[0].Program, analysis.EntryPlans[1].Program);
        }
        [Theory]
        [InlineData("#pragma require integers\n")]
        [InlineData("#if defined(DOTS_INSTANCING_ON) && SHADER_TARGET < 45\n#error low\n#endif\n")]
        [InlineData("#include_with_pragmas \"missing.hlsl\"\n")]
        [InlineData("#if SHADER_TARGET < 45\n#include \"missing.hlsl\"\n#endif\n")]
        public void DependencyModifiersAndIncompleteBaselinePreventInference(string header)
        {
            string root = Path.Combine(Path.GetTempPath(), "program-target-" + Guid.NewGuid()); Directory.CreateDirectory(root);
            try
            {
                File.WriteAllText(Path.Combine(root, "header.hlsl"), header);
                var source = HlslSource.FromDocument(new TextSnapshot("#pragma target 4.5\n#include \"header.hlsl\"\n", 1));
                var result = GuardedEntry.Build(source, new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri, new WorkspaceFileProvider(new DocumentStore()), new IncludeConfiguration(root)).Preprocessing;
                Assert.Empty(result.Macros.Get("SHADER_TARGET"));
                using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
                Assert.Throws<OperationCanceledException>(() => GuardedEntry.Build(source, "file:///cancel.hlsl", new WorkspaceFileProvider(new DocumentStore()), new IncludeConfiguration(root), cancelled.Token));
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
