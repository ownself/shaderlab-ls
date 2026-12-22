using System;
using System.Linq;
using ShaderLab.Preprocessing;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class AnalysisProfileTests
    {
        [Theory]
        [InlineData("d3d11", "SHADER_API_D3D11")]
        [InlineData("vulkan", "SHADER_API_VULKAN")]
        [InlineData("gles3", "SHADER_API_GLES3")]
        public void AnalysisProfileHasOnlyBoundedSelectors(string name, string selected)
        {
            var profile = AnalysisProfile.Parse(name)!;
            Assert.Same(profile, AnalysisProfile.Parse(name));
            Assert.Equal(10, profile.InitialMacros.Count);
            Assert.Equal(selected, Assert.Single(profile.InitialMacros, s => s.State == InitialMacroState.DefinedOne).Name);
            Assert.Equal(9, profile.InitialMacros.Count(s => s.State == InitialMacroState.Undefined));
            Assert.DoesNotContain(profile.InitialMacros, s => s.Name == "SHADER_TARGET" || s.Name == "SHADER_API_MOBILE" || s.Name == "SHADER_API_DESKTOP");
            var source = HlslSource.FromDocument(new TextSnapshot("#if defined(" + selected + ")\nfloat chosen;\n#else\n#error wrong api\n#endif\n", 1));
            var result = GuardedPreprocessor.ProcessSegments(new[] { source }, "file:///fixture.hlsl", initialMacros: profile.InitialMacros);
            Assert.Equal(GuardedAnalysisStatus.Accepted, result.Status);
            Assert.True(result.Macros.Version >= 10);
            var binding = Assert.Single(result.Macros.AtVersion(selected, 10));
            Assert.NotNull(binding.Definition);
            Assert.False(binding.Definition.Name.HasPhysicalSource);
            Assert.All(binding.Definition.Replacement, token => Assert.False(token.HasPhysicalSource));
            Assert.Empty(result.Macros.Get("SHADER_TARGET"));
            Assert.Empty(result.Macros.Get("SHADER_API_MOBILE"));
        }

        [Theory]
        [InlineData("d3d11", GuardedAnalysisStatus.Accepted)]
        [InlineData("symbolic", GuardedAnalysisStatus.ConditionalFailure)]
        public void AnalysisProfileMixedDefinedArithmeticUsesSeedAndProtectsDefinedOperand(string profile, GuardedAnalysisStatus expected)
        {
            var source = HlslSource.FromDocument(new TextSnapshot("#if defined(SHADER_API_D3D11) && SHADER_API_D3D11 == 1\nfloat selected;\n#else\n#error wrong api\n#endif\n", 1));
            var result = GuardedPreprocessor.ProcessSegments(new[] { source }, "file:///fixture.hlsl", initialMacros: AnalysisProfile.Parse(profile)!.InitialMacros);
            Assert.Equal(expected, result.Status);
            Assert.Empty(result.DependencyGaps);
            if (profile == "symbolic")
            {
                var failure = Assert.Single(result.Failures);
                Assert.Equal(ConditionalFailureKind.CompilerError, failure.Kind);
                Assert.Equal("wrong api", failure.Message);
                Assert.Equal("file:///fixture.hlsl", failure.Uri);
                Assert.False(result.Conditions.IsSatisfiable(result.Conditions.And(result.CleanDomain, failure.Condition), maximumAtoms: 32));
                Assert.All(result.Output.Fragments, fragment => Assert.False(result.Conditions.IsSatisfiable(result.Conditions.And(fragment.Condition, failure.Condition), maximumAtoms: 32)));
            }
            else { Assert.Empty(result.Failures); }
        }

        [Fact]
        public void AnalysisProfileMixedDefinedArithmeticTracksPhysicalRedefineAndUndef()
        {
            const string text = "#define SHADER_API_D3D11 2\n#if defined SHADER_API_D3D11 && SHADER_API_D3D11 == 2\nfloat redefined;\n#else\n#error wrong redefinition\n#endif\n#undef SHADER_API_D3D11\n#if !defined(SHADER_API_D3D11) && SHADER_API_D3D11 == 0\nfloat undefined;\n#else\n#error wrong undefinition\n#endif\n";
            var result = GuardedPreprocessor.ProcessSegments(new[] { HlslSource.FromDocument(new TextSnapshot(text, 1)) }, "file:///fixture.hlsl", initialMacros: AnalysisProfile.D3D11.InitialMacros);
            Assert.Equal(GuardedAnalysisStatus.Accepted, result.Status);
            Assert.Equal(2, result.Output.Fragments.Count);
        }

        [Theory]
        [InlineData("", true)]
        [InlineData("#define SHADER_TARGET 45\n", false)]
        [InlineData("#define SHADER_TARGET 0 || 45\n", true)]
        public void AnalysisProfileUndefinedConsoleDoesNotGuessUnknownReplacementGrammar(string definitions, bool expectInclude)
        {
            const string condition = "#if defined(SHADER_API_XBOXONE) && SHADER_TARGET >= 30\n#include \"console.hlsl\"\n#endif\n";
            int includes = 0;
            var source = HlslSource.FromDocument(new TextSnapshot(definitions + condition, 1));
            var result = GuardedPreprocessor.ProcessSegments(new[] { source }, "file:///fixture.hlsl", initialMacros: AnalysisProfile.D3D11.InitialMacros,
                dependencyResolver: (_, _) => { includes++; return new GuardedDependency(new GuardedIncludeSource(HlslSource.FromDocument(new TextSnapshot("float console;", 1)), "file:///console.hlsl")); });
            Assert.Equal(GuardedAnalysisStatus.Accepted, result.Status);
            Assert.Equal(expectInclude ? 1 : 0, includes);
        }

        [Fact]
        public void AnalysisProfileInitialHistorySurvivesPhysicalUndefAndUnlistedConditionsStaySymbolic()
        {
            var source = HlslSource.FromDocument(new TextSnapshot("#undef SHADER_API_D3D11\n#if defined(SHADER_API_MOBILE)\nfloat a;\n#else\nfloat b;\n#endif\n", 1));
            var result = GuardedPreprocessor.ProcessSegments(new[] { source }, "file:///fixture.hlsl", initialMacros: AnalysisProfile.D3D11.InitialMacros);
            Assert.Equal(GuardedAnalysisStatus.Accepted, result.Status);
            Assert.NotNull(Assert.Single(result.Macros.AtVersion("SHADER_API_D3D11", 10)).Definition);
            Assert.Null(Assert.Single(result.Macros.Get("SHADER_API_D3D11")).Definition);
            Assert.Empty(result.Macros.Get("SHADER_API_MOBILE"));
            Assert.Equal(2, result.Output.Fragments.Count);
        }

        [Fact]
        public void AnalysisProfileSeedExpansionMapsToPhysicalInvocationWithoutDefinitionOrigins()
        {
            var environment = new MacroEnvironment();
            foreach (var seed in AnalysisProfile.D3D11.InitialMacros) { seed.Apply(environment); }
            const string uri = "file:///fixture.hlsl";
            var source = HlslSource.FromDocument(new TextSnapshot("// 😀\n#define ALIAS SHADER_API_D3D11\n#define CAT(a,b) a##b\nfloat x = ALIAS; float y = SHADER_API_D3D11; float z = CAT(v,SHADER_API_D3D11);", 1));
            var result = environment.Process(source, uri);
            Assert.Empty(result.Limitations);
            Assert.All(result.Tokens, t => { Assert.True(t.HasPhysicalSource); Assert.Equal(uri, t.Uri); Assert.All(t.Origins, o => { Assert.True(o.Definition.HasPhysicalSource); Assert.NotEmpty(o.Definition.Uri); }); });
            var direct = result.Tokens.Single(t => t.Text == "1" && t.Origins.Count == 0);
            Assert.Equal(source.Document.Text.IndexOf("SHADER_API_D3D11;", StringComparison.Ordinal), direct.Span.Start);
            Assert.Equal("SHADER_API_D3D11".Length, direct.Span.Length);
            Assert.Empty(AnalysisProfile.Symbolic.InitialMacros);
        }
    }
}
