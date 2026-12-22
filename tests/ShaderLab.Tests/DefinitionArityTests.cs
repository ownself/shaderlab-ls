using System;
using System.IO;
using System.Linq;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests;

public sealed class DefinitionArityTests
{
    [Theory]
    [InlineData("helper(1.0)", 1)]
    [InlineData("helper(1.0,2.0)", 1)]
    [InlineData("helper()", 0)]
    [InlineData("helper(float2(1,2).x)", 1)]
    [InlineData("helper(1,)", 2)]
    public void CompleteCallsRejectOnlyClearlyDifferentArity(string call, int expected)
    {
        string text = "float helper(float x){return x;}\nfloat helper(float x,float y){return x;}\nfloat use(){return " + call + ";}";
        var store = new DocumentStore();
        string uri = new Uri(Path.Combine(Path.GetTempPath(), "arity.hlsl")).AbsoluteUri;
        store.Open(uri, "hlsl", text, 1);
        var host = new DocumentAnalysis(store.Get(uri)!);
        var locations = HlslFeatureProvider.Definitions(host, text.LastIndexOf("helper", StringComparison.Ordinal));
        Assert.Equal(expected, locations.Count);
        if (expected == 1) Assert.Equal(call == "helper(1.0,2.0)" ? 1 : 0, locations[0].Range.Start.Line);
    }
    [Fact]
    public void IncompleteSignatureWithDefaultIsNotDiscarded()
    {
        string text = "float helper(float x,float y=1); float use(){return helper(1);}";
        var store = new DocumentStore(); string uri = new Uri(Path.Combine(Path.GetTempPath(), "arity-default.hlsl")).AbsoluteUri;
        store.Open(uri, "hlsl", text, 1);
        Assert.Single(HlslFeatureProvider.Definitions(new DocumentAnalysis(store.Get(uri)!), text.LastIndexOf("helper", StringComparison.Ordinal)));
    }
}
