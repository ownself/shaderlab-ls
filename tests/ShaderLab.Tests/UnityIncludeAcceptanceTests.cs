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
    public sealed class UnityIncludeAcceptanceTests
    {
        [Fact]
        public void ConfiguredRealHeadersResolveDefinitionsWithoutHardcodedMachinePaths()
        {
            // Optional integration corpus; absence is explicitly not real-corpus acceptance.
            string? directory = Environment.GetEnvironmentVariable("SHADERLAB_TEST_UNITY_INCLUDE");
            string? header = Environment.GetEnvironmentVariable("SHADERLAB_TEST_UNITY_HEADER");
            string? symbol = Environment.GetEnvironmentVariable("SHADERLAB_TEST_UNITY_SYMBOL");
            if (directory == null || header == null || symbol == null) { return; }
            Assert.True(File.Exists(Path.Combine(directory, header)));
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-real-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string uri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri;
                string text = "#include \"" + header + "\"\nfloat f(){ return " + symbol + "; }";
                var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1); var analysis = new DocumentAnalysis(store.Get(uri)!);
                var capture = EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(root, new[] { directory }, undefinedMacrosAreZero: Environment.GetEnvironmentVariable("SHADERLAB_TEST_CLOSED_MACROS") == "1"), CancellationToken.None);
                if (Environment.GetEnvironmentVariable("SHADERLAB_TEST_GUARDED") == "1")
                {
                    var guarded = GuardedEntry.Build(analysis.Hlsl!.Lex.Source, uri, new WorkspaceFileProvider(store), new IncludeConfiguration(root, new[] { directory }), CancellationToken.None);
                    Assert.True(guarded.Preprocessing.Limitations.Count == 0, string.Join(Environment.NewLine, guarded.Preprocessing.Limitations));
                    if (Environment.GetEnvironmentVariable("SHADERLAB_TEST_STRUCTURE") == "1")
                    {
                        var structure = ShaderLab.Preprocessing.GuardedStructure.Build(guarded.Preprocessing);
                        Assert.True(structure.Limitations.Count == 0, string.Join(Environment.NewLine, structure.Limitations));
                        Assert.Contains(structure.Declarations, d => d.Tokens.Any(t => t.Text == symbol));
                        return;
                    }
                    var declarations = Environment.GetEnvironmentVariable("SHADERLAB_TEST_STRUCTURAL_DECLARATIONS") == "1"
                        ? GuardedDeclarations.BuildStructural(guarded.Preprocessing, guarded.Snapshot, uri, analysis.Source)
                        : GuardedDeclarations.Build(guarded.Preprocessing, guarded.Snapshot, uri, analysis.Source);
                    Assert.True(declarations.Limitations.Count == 0, string.Join(Environment.NewLine, declarations.Limitations));
                    Assert.Contains(declarations.Declarations, d => d.Symbol.Name == symbol);
                    if (Environment.GetEnvironmentVariable("SHADERLAB_TEST_STRUCTURAL_DECLARATIONS") == "1")
                    {
                        var matches = GuardedLookup.Resolve(declarations, guarded.Preprocessing.Conditions, uri, text.LastIndexOf(symbol, StringComparison.Ordinal));
                        Assert.NotEmpty(matches);
                        Assert.All(matches, match => Assert.StartsWith(new Uri(Path.GetFullPath(directory) + Path.DirectorySeparatorChar).AbsoluteUri, match.Composition.Original(match.Symbol.Declaration)!.Value.Uri));
                    }
                    return;
                }
                Assert.True(capture.Limitations.Count == 0 || analysis.Guarded != null, string.Join(Environment.NewLine, capture.Limitations));
                Assert.True(analysis.Composed.Count != 0 || analysis.Guarded != null);
                if (analysis.Guarded != null)
                { Assert.False(Assert.Single(analysis.RoutedEntries).CompatibilityAttempted); }
                var definitions = HlslFeatureProvider.Definitions(analysis, text.LastIndexOf(symbol, StringComparison.Ordinal));
                Assert.NotEmpty(definitions);
                Assert.All(definitions, definition =>
                {
                    Assert.StartsWith(new Uri(Path.GetFullPath(directory) + Path.DirectorySeparatorChar).AbsoluteUri, definition.Uri);
                    string target = File.ReadAllText(new Uri(definition.Uri).LocalPath);
                    var source = new ShaderLab.Text.TextSnapshot(target, 1);
                    int start = source.GetOffset(new ShaderLab.Text.TextPosition(definition.Range.Start.Line, definition.Range.Start.Character));
                    int end = source.GetOffset(new ShaderLab.Text.TextPosition(definition.Range.End.Line, definition.Range.End.Character));
                    Assert.Equal(symbol, target.Substring(start, end - start));
                });
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
