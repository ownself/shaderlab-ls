using System;
using System.IO;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests;

public sealed class HoverWrittenRangeTests
{
    [Theory]
    [InlineData("float f(float p){float local=p;return local;}", "local")]
    [InlineData("#if FLAG\nstruct S{float field;};\n#else\nstruct S{int field;};\n#endif\nfloat f(S p){return p.field;}", "field")]
    public void GuardedHoverHighlightsOriginalQueryToken(string body, string name)
    {
        string root = Path.Combine(Path.GetTempPath(), "hover-range-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string text = "// 😀 original coordinates\r\n" + body;
            var store = new DocumentStore(); string uri = new Uri(Path.Combine(root, "host.hlsl")).AbsoluteUri;
            store.Open(uri, "hlsl", text, 1); var host = new DocumentAnalysis(store.Get(uri)!);
            var route = new RoutedHlslEntry(new TextSpan(0, text.Length), new[] { host.Hlsl!.Lex.Source }, uri,
                new WorkspaceFileProvider(store), new IncludeConfiguration(root), new DependencySnapshot(new WorkspaceFileProvider(store)), host.Source, CancellationToken.None);
            var view = host.GuardedView(route.Analysis, route.Conditions);
            int offset = text.LastIndexOf(name, StringComparison.Ordinal);
            var hover = HlslFeatureProvider.Hover(view, offset + 1);
            Assert.NotNull(hover);
            var expected = LspRange.From(host.Source, new TextSpan(offset, name.Length));
            Assert.Equal(expected.Start.Line, hover!.Range.Start.Line);
            Assert.Equal(expected.Start.Character, hover.Range.Start.Character);
            Assert.Equal(expected.End.Line, hover.Range.End.Line);
            Assert.Equal(expected.End.Character, hover.Range.End.Character);
        }
        finally { Directory.Delete(root, true); }
    }
}
