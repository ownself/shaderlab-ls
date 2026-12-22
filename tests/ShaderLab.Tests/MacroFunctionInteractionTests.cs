using System;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests;

public sealed class MacroFunctionInteractionTests
{
    [Theory]
    [InlineData("UNKNOWN(input) return input;", true)]
    [InlineData("UNKNOWN(input) float input; return input;", false)]
    [InlineData("{float input;} UNKNOWN(input) return input;", true)]
    public void WrittenParameterFallbackRespectsVisibleWrittenShadowing(string body, bool expected)
    {
        string text = "#define WRAP(n,p) float n(p)\nWRAP(f,float input){" + body + "}";
        string uri = new Uri(Path.Combine(Path.GetTempPath(), "written-shadow.hlsl")).AbsoluteUri;
        var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
        var result = WrittenMacroParameter.Query(new DocumentAnalysis(store.Get(uri)!), text.LastIndexOf("input", StringComparison.Ordinal), new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
        Assert.Equal(expected, result != null && result.Locations.Count > 0);
    }
    [Theory]
    [InlineData("field", true)]
    [InlineData("xyz", true)]
    [InlineData("xyw", false)]
    [InlineData("xrg", false)]
    public void WrittenFieldsAndSelectionsKeepOriginalFieldOrigin(string query, bool expected)
    {
        string member = query == "field" ? "input.field" : "input.field." + query;
        string text = "#define WRAP(n,p) float n(p)\nstruct Input{float3 field;}; WRAP(f,Input input){UNKNOWN(input) return " + member + ";}";
        string uri = new Uri(Path.Combine(Path.GetTempPath(), "written-field.hlsl")).AbsoluteUri;
        var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
        var result = WrittenMemberNavigation.Query(new DocumentAnalysis(store.Get(uri)!), text.LastIndexOf(query, StringComparison.Ordinal), new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
        Assert.Equal(expected, result != null && result.Locations.Count > 0);
        if (expected) Assert.Equal(text.IndexOf("field;", StringComparison.Ordinal), store.Get(uri)!.Snapshot.GetOffset(new ShaderLab.Text.TextPosition(result!.Locations[0].Range.Start.Line, result.Locations[0].Range.Start.Character)));
    }
    [Theory]
    [InlineData("float local; UNKNOWN(input) return local;", true)]
    [InlineData("UNKNOWN(input) return local; float local;", false)]
    [InlineData("{float local;} UNKNOWN(input) return local;", false)]
    public void WrittenLocalOriginsRespectOrderAndSiblingScopes(string body, bool expected)
    {
        string text = "#define WRAP(n,p) float n(p)\nWRAP(f,float input){" + body + "}";
        string uri = new Uri(Path.Combine(Path.GetTempPath(), "written-local.hlsl")).AbsoluteUri;
        var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
        int offset = text.IndexOf("return local", StringComparison.Ordinal) + 7;
        var result = WrittenValueNavigation.Query(new DocumentAnalysis(store.Get(uri)!), offset, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
        Assert.Equal(expected, result != null && result.Locations.Count > 0);
    }
    [Theory]
    [InlineData("wet")]
    [InlineData("edge")]
    [InlineData("mask")]
    public void TransparentHeaderRetainsBufferAndResourceOrigins(string name)
    {
        string text = "#define HEAD(n,p) void n(p, inout half4 output : COLOR)\nOPAQUE\nCBUFFER_START(Material)\nfloat wet;\nint edge;\nCBUFFER_END\nsampler2D mask;\nHEAD(f,float input){return " + name + ";}";
        string uri = new Uri(Path.Combine(Path.GetTempPath(), "transparent-buffer.hlsl")).AbsoluteUri;
        var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
        var result = WrittenValueNavigation.Query(new DocumentAnalysis(store.Get(uri)!), text.LastIndexOf(name, StringComparison.Ordinal), new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
        Assert.NotNull(result); Assert.Single(result!.Locations);
        int expected = text.IndexOf(name + ";", StringComparison.Ordinal);
        Assert.Equal(expected, store.Get(uri)!.Snapshot.GetOffset(new ShaderLab.Text.TextPosition(result.Locations[0].Range.Start.Line, result.Locations[0].Range.Start.Character)));
    }
    [Theory]
    [InlineData("inout half4 output : COLOR", true)]
    [InlineData("inout half4 wet : COLOR", false)]
    [InlineData("inout half4 output : COLOR, float extra", false)]
    public void AppendedHeaderParameterCannotShadowWrittenOrigin(string suffix, bool expected)
    {
        string text = "#define HEAD(n,p) void n(p, " + suffix + ")\nfloat wet; HEAD(f,float input){return wet;}";
        string uri = new Uri(Path.Combine(Path.GetTempPath(), "transparent-shadow.hlsl")).AbsoluteUri;
        var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
        var result = WrittenValueNavigation.Query(new DocumentAnalysis(store.Get(uri)!), text.LastIndexOf("wet", StringComparison.Ordinal), new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
        Assert.Equal(expected, result != null && result.Locations.Count > 0);
    }
    [Fact]
    public void StructDeclarationMacroSelectsDefinesNotRecoveredPrototype()
    {
        string text = "#define INPUT\n#define MERGE(x) float extra;\nstruct S{\nINPUT\nMERGE(TEXCOORD7)\n};";
        string uri = new Uri(Path.Combine(Path.GetTempPath(), "declaration-macro.hlsl")).AbsoluteUri;
        var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
        var host = new DocumentAnalysis(store.Get(uri)!);
        foreach (string name in new[] { "INPUT", "MERGE" })
        {
            var result = DeclarationMacroNavigation.Query(host, text.LastIndexOf(name, StringComparison.Ordinal), new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            Assert.NotNull(result); Assert.Single(result!.Locations); Assert.All(result.Status.Candidates, c => Assert.Equal("Macro", c.Kind));
            Assert.Equal(name == "INPUT" ? 0 : 1, result.Locations[0].Range.Start.Line);
        }
        Assert.Null(DeclarationMacroNavigation.Query(host, text.LastIndexOf("TEXCOORD7", StringComparison.Ordinal), new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None));
    }
    [Fact]
    public void WrittenParameterOriginRemainsAvailableAfterOpaqueStatement()
    {
        string text = "#define WRAP(n,p) float n(p)\nWRAP(f,float input){UNKNOWN(input) return input;}";
        string uri = new Uri(Path.Combine(Path.GetTempPath(), "written-origin.hlsl")).AbsoluteUri;
        var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
        var result = WrittenMacroParameter.Query(new DocumentAnalysis(store.Get(uri)!), text.LastIndexOf("input", StringComparison.Ordinal), new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
        Assert.NotNull(result);
        Assert.Single(result.Locations);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PhysicalMemberSuggestionsUseExplicitParameterType(bool alternative)
    {
        string header = alternative ? "#if FEATURE\nfloat f(Input input)\n#else\nWRAP(f,Input input)\n#endif\n" : "WRAP(f,Input input)\n";
        string text = "#define WRAP(n,p) float n(p)\nstruct Input { float field; float other; };\n" + header + "{return input.field;}";
        string uri = new Uri(Path.Combine(Path.GetTempPath(), "physical-completion.hlsl")).AbsoluteUri;
        var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
        var result = PhysicalMemberCompletion.Query(new DocumentAnalysis(store.Get(uri)!), text.LastIndexOf(".field", StringComparison.Ordinal) + 1, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
        Assert.NotNull(result);
        Assert.Equal(new[] { "field", "other" }, result.Items.Select(i => i.Label).OrderBy(s => s).ToArray());
        Assert.All(result.Items, item => Assert.Contains("Potential", item.Detail));
    }
    [Fact]
    public void PhysicalCompletionDoesNotClaimUnknownReceiverOrIgnoreCancellation()
    {
        string text = "#define WRAP(n,p) float n(p)\nWRAP(f,Missing input){return input.field;}";
        string uri = new Uri(Path.Combine(Path.GetTempPath(), "unknown-completion.hlsl")).AbsoluteUri;
        var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
        var analysis = new DocumentAnalysis(store.Get(uri)!);
        int offset = text.LastIndexOf(".field", StringComparison.Ordinal) + 1;
        var result = PhysicalMemberCompletion.Query(analysis, offset, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
        Assert.True(result == null || result.Items.Count == 0);
        Assert.Throws<OperationCanceledException>(() => PhysicalMemberCompletion.Query(analysis, offset, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), new CancellationToken(true)));
    }
    [Theory]
    [InlineData("float", true)]
    [InlineData("int", false)]
    public void PhysicalAlternativeHeadersRequireMatchingWrittenParameterTypes(string alternateType, bool expected)
    {
        string text = "#define WRAP(n,p) float n(p)\n#if FEATURE\nfloat f(" + alternateType + " input) : SV_Target\n#else\nWRAP(f,float input)\n#endif\n{return input;}";
        string uri = new Uri(Path.Combine(Path.GetTempPath(), "alternative-physical.hlsl")).AbsoluteUri;
        var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
        var result = ExploratoryDefinition.QueryCore(new DocumentAnalysis(store.Get(uri)!), text.LastIndexOf("input", StringComparison.Ordinal), new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), default, 100000, 100000, 256, 32, 128);
        Assert.True(result.Locations.Count == (expected ? 2 : 0), result.Status.Outcome + " " + string.Join(";", result.Status.Gaps.Select(g => g.Kind + ":" + g.Reason)));
    }
    [Theory]
    [InlineData("#define INNER(x) Apply(x);\n#define OUTER(p) INNER(p)", true)]
    [InlineData("#define ACCESS(a,b) a##Array[index].b\n#define VALUE ACCESS(buffer,amount)\n#define INNER(x,s) Apply(x,s);\n#define OUTER(p) INNER(p,VALUE)", true)]
    [InlineData("#define bufferArray injected\n#define ACCESS(a,b) a##Array[index].b\n#define VALUE ACCESS(buffer,amount)\n#define INNER(x,s) Apply(x,s);\n#define OUTER(p) INNER(p,VALUE)", false)]
    [InlineData("#define VALUE settings.amount\n#define INNER(x,s) Apply(x,s);\n#define OUTER(p) INNER(p,VALUE)", true)]
    [InlineData("#define VALUE NEXT\n#define NEXT VALUE\n#define INNER(x,s) Apply(x,s);\n#define OUTER(p) INNER(p,VALUE)", false)]
    [InlineData("#define VALUE float injected;\n#define INNER(x,s) Apply(x,s);\n#define OUTER(p) INNER(p,VALUE)", false)]
    [InlineData("#define VALUE a##b\n#define INNER(x,s) Apply(x,s);\n#define OUTER(p) INNER(p,VALUE)", false)]
    [InlineData("#define GET(x) x.id\n#define INNER(x) { Apply(GET(x)); }\n#define OUTER(p) INNER(p)", true)]
    [InlineData("#define INNER(x,s) Apply(x.id,s);\n#define OUTER(p) INNER(p,strength)", true)]
    [InlineData("#define INNER(x)\n#define OUTER(p) INNER(p)", true)]
    [InlineData("#define INNER(x) OUTER(x)\n#define OUTER(p) INNER(p)", false)]
    [InlineData("#define INNER(x) float injected;\n#define OUTER(p) INNER(p)", false)]
    public void ForwardedStatementMacrosRequireClosedNonDeclaringEffects(string definitions, bool expected)
    {
        string text = "#define WRAP(n,p) float n(p)\n" + definitions + "\nWRAP(f,float input){ OUTER(input) return input; }";
        string uri = new Uri(Path.Combine(Path.GetTempPath(), "forwarded-statement.hlsl")).AbsoluteUri;
        var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
        var result = ExploratoryDefinition.QueryCore(new DocumentAnalysis(store.Get(uri)!), text.LastIndexOf("input", StringComparison.Ordinal), new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), default, 100000, 100000, 256, 32, 128);
        Assert.Equal(expected, result.Locations.Count > 0);
    }
    [Fact]
    public void EmptyStatementMacroDoesNotHideFollowingParameterUse()
    {
        string text = "#define WRAP(n,p) float n(p)\n#define EMPTY(p)\nWRAP(f,float input){ EMPTY(input) return input; }";
        string uri = new Uri(Path.Combine(Path.GetTempPath(), "empty-statement.hlsl")).AbsoluteUri;
        var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
        var analysis = new DocumentAnalysis(store.Get(uri)!);
        var result = ExploratoryDefinition.QueryCore(analysis, text.LastIndexOf("input", StringComparison.Ordinal), new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), default, 100000, 100000, 256, 32, 128);
        Assert.NotEmpty(result.Locations);
    }
    [Fact]
    public void ErasedMacroArgumentIsNotAReferenceOrigin()
    {
        string text = "#define WRAP(n,p) float n(p)\n#define EMPTY(p)\nWRAP(f,float input){ EMPTY(input) return input; }";
        string uri = new Uri(Path.Combine(Path.GetTempPath(), "erased-argument.hlsl")).AbsoluteUri;
        var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
        var result = ExploratoryDefinition.QueryCore(new DocumentAnalysis(store.Get(uri)!), text.IndexOf("EMPTY(input)", StringComparison.Ordinal) + 6, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), default, 100000, 100000, 256, 32, 128);
        Assert.Empty(result.Locations);
    }
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ObservedHeaderExpansionSharesParameterAndLocalInteractions(bool alternative, bool shader)
    {
        const string macro = "#if API\nstruct Output { float4 color; };\n#define WRAP(name, parameter) Output name(parameter)\n#else\n#define WRAP(name, parameter) float4 name(parameter) : SV_Target\n#endif\n";
        string header = alternative ? "#if FEATURE\nfloat4 frag(Input IN)\n#else\nWRAP(frag, Input IN)\n#endif\n" : "WRAP(frag, Input IN)\n";
        string text = macro + "struct Input { float4 color; };\n" + header + "{ float4 local = IN.color; return local + IN.color; }";
        if (shader) text = "Shader \"Synthetic\" { SubShader { Pass { HLSLPROGRAM\n" + text + "\nENDHLSL\n} } }";
        string uri = new Uri(Path.Combine(Path.GetTempPath(), shader ? "macro-interaction.shader" : "macro-interaction.hlsl")).AbsoluteUri;
        var store = new DocumentStore(); store.Open(uri, shader ? "shaderlab" : "hlsl", text, 1);
        var analysis = new DocumentAnalysis(store.Get(uri)!);
        EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
        foreach (string name in new[] { "local", "IN" })
        {
            int offset = text.LastIndexOf(name, StringComparison.Ordinal);
            Assert.NotEmpty(HlslFeatureProvider.Definitions(analysis, offset));
            Assert.NotNull(HlslFeatureProvider.Hover(analysis, offset));
        }
    }
}
