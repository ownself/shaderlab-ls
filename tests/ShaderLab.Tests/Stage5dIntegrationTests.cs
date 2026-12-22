using System;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class Stage5dIntegrationTests
    {
        [Theory]
        [InlineData("struct S {float field;}; float f(float a); float use(S value){return value.field+f(1);}")]
        [InlineData("struct S {float field;}; float f(S a); float use(S value){return f(value);}")]
        [InlineData("float f(float a[2]); float use(){float a[2]; return f(a);}")]
        [InlineData("float f(Texture2D<float4> t,SamplerState s); float use(Texture2D<float4> t,SamplerState s){return f(t,s);}")]
        [InlineData("float4 use(float4 position : POSITION) : SV_POSITION {return UnityObjectToClipPos(position);}")]
        [InlineData("float use(Missing value){return value.typo+UNITY_UNKNOWN(1,2);}")]
        [InlineData("#define VALUE value\nstruct S {float field;}; float use(S value){return VALUE.typo;}")]
        [InlineData("struct S {float field;}; float use(S value){return value.;}")]
        [InlineData("float f(int a); float use(){return f(1,);}")]
        public void FixedValidAndUnknownRecoveryMatrixHasNoUnexplainedErrors(string body)
        {
            NoErrors(MissingFieldDiagnosticsTests.AnalyzeText(MissingFieldDiagnosticsTests.Shader(body)));
        }

        [Fact]
        public void BothRulesRepairIndependentlyAndRestoreExactUtf16Ranges()
        {
            const string declarations = "struct S {float field;}; float f(int a);\n";
            const string line = "float use(S value){/*😀*/ return value.fielx+f(1,2);}";
            var bad = DiagnosticsProvider.Build(MissingFieldDiagnosticsTests.AnalyzeText(MissingFieldDiagnosticsTests.Shader(declarations + line))).Diagnostics;
            Assert.Equal(2, bad.Count);
            foreach (var (code, token) in new[] { ("HlslMissingField", "fielx"), ("HlslArgumentCount", "f") })
            {
                var diagnostic = Assert.Single(bad, d => d.Code == code);
                int start = line.IndexOf(token == "f" ? "f(1,2)" : token, StringComparison.Ordinal);
                Assert.Equal(1, diagnostic.Severity);
                Assert.Equal(3, diagnostic.Range.Start.Line); Assert.Equal(3, diagnostic.Range.End.Line);
                Assert.Equal(start, diagnostic.Range.Start.Character); Assert.Equal(start + token.Length, diagnostic.Range.End.Character);
            }
            var restored = DiagnosticsProvider.Build(MissingFieldDiagnosticsTests.AnalyzeText(MissingFieldDiagnosticsTests.Shader(declarations + line))).Diagnostics;
            Assert.Equal(bad.Select(d => (d.Code, d.Range.Start.Line, d.Range.Start.Character, d.Range.End.Line, d.Range.End.Character)),
                restored.Select(d => (d.Code, d.Range.Start.Line, d.Range.Start.Character, d.Range.End.Line, d.Range.End.Character)));
            var fieldFixed = DiagnosticsProvider.Build(MissingFieldDiagnosticsTests.AnalyzeText(MissingFieldDiagnosticsTests.Shader(declarations + line.Replace("fielx", "field", StringComparison.Ordinal)))).Diagnostics;
            Assert.Equal("HlslArgumentCount", Assert.Single(fieldFixed).Code);
            NoErrors(MissingFieldDiagnosticsTests.AnalyzeText(MissingFieldDiagnosticsTests.Shader(declarations + line.Replace("fielx", "field", StringComparison.Ordinal).Replace("f(1,2)", "f(1)", StringComparison.Ordinal))));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ConfiguredRealUnityHeaderShaderTargetsHaveNoUnexplainedErrors(bool entryParameter)
        {
            // Same opt-in paths as UnityIncludeAcceptanceTests. An unconfigured run is not corpus evidence.
            string? directory = Environment.GetEnvironmentVariable("SHADERLAB_TEST_UNITY_INCLUDE");
            string? header = Environment.GetEnvironmentVariable("SHADERLAB_TEST_UNITY_HEADER");
            string? symbol = Environment.GetEnvironmentVariable("SHADERLAB_TEST_UNITY_SYMBOL");
            if (directory == null && header == null && symbol == null) { return; }
            Assert.False(string.IsNullOrWhiteSpace(directory)); Assert.False(string.IsNullOrWhiteSpace(header)); Assert.False(string.IsNullOrWhiteSpace(symbol));
            Assert.True(File.Exists(Path.Combine(directory!, header!)));
            // These two known source probes avoid treating a function group or vector as a scalar.
            string probe = symbol switch
            {
                "unity_DeltaTime" => "float use(){return unity_DeltaTime.x;}\n",
                "JenkinsHash" => "uint use(){return JenkinsHash(1u);}\n",
                _ => throw new InvalidOperationException("This bounded corpus target requires unity_DeltaTime or JenkinsHash.")
            };
            string body = "#include \"" + header + "\"\n" + probe + (entryParameter
                ? "float4 vert(float4 position : POSITION) : SV_POSITION { return position; }\n"
                : string.Empty);
            WithConfiguredAnalysis(MissingFieldDiagnosticsTests.Shader(body), new[] { directory! }, analysis =>
            {
                Assert.NotEmpty(analysis.RoutedEntries);
                // Confirm real dependency resolution, not merely a missing-include veto.
                int occurrence = analysis.Source.Text.LastIndexOf(symbol!, StringComparison.Ordinal);
                Assert.True(occurrence >= 0);
                var definitions = HlslFeatureProvider.Definitions(analysis, occurrence);
                Assert.NotEmpty(definitions);
                Assert.All(definitions, definition =>
                {
                    Assert.StartsWith(new Uri(Path.GetFullPath(directory!) + Path.DirectorySeparatorChar).AbsoluteUri, definition.Uri);
                    string target = File.ReadAllText(new Uri(definition.Uri).LocalPath);
                    var source = new ShaderLab.Text.TextSnapshot(target, 1);
                    int start = source.GetOffset(new ShaderLab.Text.TextPosition(definition.Range.Start.Line, definition.Range.Start.Character));
                    int end = source.GetOffset(new ShaderLab.Text.TextPosition(definition.Range.End.Line, definition.Range.End.Character));
                    Assert.Equal(symbol, target.Substring(start, end - start));
                });
                NoErrors(analysis);
            });
        }

        [Fact]
        public void ConfiguredExternalValidShaderCorpusHasNoUnexplainedErrors()
        {
            string? directory = Environment.GetEnvironmentVariable("SHADERLAB_TEST_VALID_CORPUS");
            if (directory == null) { return; }
            Assert.True(Directory.Exists(directory));
            string[] files = Directory.GetFiles(directory, "*.shader", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal).ToArray();
            Assert.NotEmpty(files);
            foreach (string file in files)
            {
                var store = new DocumentStore(); string uri = new Uri(Path.GetFullPath(file)).AbsoluteUri;
                store.Open(uri, "shaderlab", File.ReadAllText(file), 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
                EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(directory), CancellationToken.None);
                NoErrors(analysis);
            }
        }

        private static void WithConfiguredAnalysis(string text, string[] includes, Action<DocumentAnalysis> check)
        {
            string root = Path.Combine(Path.GetTempPath(), "stage5d-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                var store = new DocumentStore(); string uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
                store.Open(uri, "shaderlab", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
                EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(root, includes), CancellationToken.None);
                check(analysis);
            }
            finally { Directory.Delete(root, true); }
        }
        private static void NoErrors(DocumentAnalysis analysis)
        {
            var errors = DiagnosticsProvider.Build(analysis).Diagnostics.Where(d => d.Severity == 1).ToArray();
            Assert.True(errors.Length == 0, string.Join("; ", errors.Select(d => d.Code + ": " + d.Message)));
        }
    }
}
