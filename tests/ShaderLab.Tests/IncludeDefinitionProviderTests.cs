using System;
using System.IO;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class IncludeDefinitionProviderTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "include-definition-" + Guid.NewGuid().ToString("N"));
        private readonly DocumentStore store = new DocumentStore();
        public IncludeDefinitionProviderTests() { Directory.CreateDirectory(root); File.WriteAllText(Path.Combine(root, "header.hlsl"), "float field;"); }
        private DocumentAnalysis Host(string text, string language = "hlsl")
        {
            string uri = new Uri(Path.Combine(root, "host." + (language == "hlsl" ? "hlsl" : "shader"))).AbsoluteUri;
            store.Open(uri, language, text, 1); return new DocumentAnalysis(store.Get(uri)!);
        }
        [Theory]
        [InlineData("#if 0")]
        [InlineData("#if UNKNOWN")]
        public void WrittenDependencyNavigatesWithoutClaimingActiveBinding(string condition)
        {
            string text = "// 😀 UTF16\n#pragma unsupported_effect\n" + condition + "\n#include \"header.hlsl\"\n#endif";
            var host = Host(text);
            var location = Assert.Single(IncludeDefinitionProvider.Definitions(host, text.IndexOf("header", StringComparison.Ordinal), new WorkspaceFileProvider(store), new IncludeConfiguration(root))!);
            Assert.Equal(new Uri(Path.Combine(root, "header.hlsl")).AbsoluteUri, location.Uri);
            Assert.Equal((0, 0, 0, 0), (location.Range.Start.Line, location.Range.Start.Character, location.Range.End.Line, location.Range.End.Character));
            File.Delete(Path.Combine(root, "header.hlsl"));
            Assert.Empty(IncludeDefinitionProvider.Definitions(host, text.IndexOf("header", StringComparison.Ordinal), new WorkspaceFileProvider(store), new IncludeConfiguration(root))!);
        }
        [Theory]
        [InlineData("// #include \"header.hlsl\"")]
        [InlineData("/* #include \"header.hlsl\" */")]
        [InlineData("#define PATH \"header.hlsl\"\n#include PATH")]
        [InlineData("float x; // \"header.hlsl\"")]
        public void NonDirectiveAndMacroOperandsAreNotLiteralNavigation(string text)
        {
            Assert.Null(IncludeDefinitionProvider.Definitions(Host(text), text.IndexOf("header", StringComparison.Ordinal), new WorkspaceFileProvider(store), new IncludeConfiguration(root)));
        }
        [Fact]
        public void ShaderOutsideHlslAndQuoteBoundariesAreExcludedAndCancellationIsObserved()
        {
            string text = "Shader \"T\" {\n// #include \"header.hlsl\"\nSubShader { Pass { HLSLPROGRAM\n#include \"header.hlsl\"\nENDHLSL\n} } }";
            var host = Host(text, "shaderlab"); var provider = new WorkspaceFileProvider(store); var config = new IncludeConfiguration(root);
            Assert.Null(IncludeDefinitionProvider.Definitions(host, text.IndexOf("header", StringComparison.Ordinal), provider, config));
            int start = text.LastIndexOf("header", StringComparison.Ordinal);
            Assert.Single(IncludeDefinitionProvider.Definitions(host, start, provider, config)!);
            Assert.Null(IncludeDefinitionProvider.Definitions(host, start - 1, provider, config));
            Assert.Null(IncludeDefinitionProvider.Definitions(host, start + "header.hlsl".Length, provider, config));
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            Assert.Throws<OperationCanceledException>(() => IncludeDefinitionProvider.Definitions(host, start, provider, config, cancel.Token));
        }
        [Fact]
        public void CommentedShaderPassDoesNotInventAnIncludeRegion()
        {
            string text = "Shader \"T\" { /* Pass { HLSLPROGRAM\n#include \"header.hlsl\"\nENDHLSL\n} */ Properties { _Label(\"header.hlsl\", Float) = 0 } }";
            var host = Host(text, "shaderlab");
            Assert.Null(IncludeDefinitionProvider.Definitions(host, text.IndexOf("header", StringComparison.Ordinal), new WorkspaceFileProvider(store), new IncludeConfiguration(root)));
            Assert.Null(IncludeDefinitionProvider.Definitions(host, text.LastIndexOf("header", StringComparison.Ordinal), new WorkspaceFileProvider(store), new IncludeConfiguration(root)));
        }
        [Fact]
        public void LiteralRegionsDoNotDependOnShaderParserRecoveryOrEntryBinding()
        {
            string text = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n#pragma unsupported\nfloat broken(\nENDHLSL\n} Pass { HLSLPROGRAM\n#include \"header.hlsl\"\nENDHLSL\n} } }";
            var host = Host(text, "shaderlab");
            Assert.Single(IncludeDefinitionProvider.Definitions(host, text.IndexOf("header", StringComparison.Ordinal), new WorkspaceFileProvider(store), new IncludeConfiguration(root))!);
        }
        public void Dispose() { Directory.Delete(root, true); }
    }
}
