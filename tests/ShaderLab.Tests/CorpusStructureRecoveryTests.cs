using System;
using System.Collections.Generic;
using System.Linq;
using ShaderLab.Semantics;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using Xunit;

namespace ShaderLab.Tests;

public sealed class CorpusStructureRecoveryTests
{
    private static IEnumerable<HlslNode> Nodes(HlslNode root)
    {
        var stack = new Stack<HlslNode>(); stack.Push(root);
        while (stack.Count > 0) { var node = stack.Pop(); yield return node; foreach (var child in node.Elements.OfType<HlslNode>()) stack.Push(child); }
    }
    private static HlslParseResult Parse(string text)
    {
        var parse = HlslParser.Parse(new TextSnapshot(text, 0));
        var tokens = new List<HlslToken>();
        void Collect(HlslNode node) { foreach (var e in node.Elements) { if (e is HlslToken t && !t.IsMissing) tokens.Add(t); else if (e is HlslNode n) Collect(n); } }
        Collect(parse.Root); Assert.Equal(parse.Lex.Tokens, tokens);
        Assert.Equal(text, string.Concat(tokens.Select(t => string.Concat(t.LeadingTrivia.Select(v => v.Text)) + t.Text)));
        return parse;
    }
    [Theory]
    [InlineData("OPAQUE_MARKER\nif (value > 0) { value += 1; }")]
    [InlineData("OPAQUE_MARKER\nwhile (value > 0) { value -= 1; }")]
    [InlineData("OPAQUE_MARKER\nif (value > 0) value += 1; else if (value < 0) value -= 1;")]
    public void OpaqueStatementPrefixCannotManufactureKeywordFunction(string statement)
    {
        string text = "float Probe(float value) { " + statement + " return value; }";
        var parse = Parse(text);
        Assert.Single(Nodes(parse.Root), n => n.Kind == HlslNodeKind.Function);
        Assert.Contains(Nodes(parse.Root), n => n.Kind == HlslNodeKind.IfStatement || n.Kind == HlslNodeKind.WhileStatement);
        var sem = HlslBinder.Bind(parse);
        Assert.Single(sem.Symbols, s => s.Kind == HlslSymbolKind.Function);
        Assert.Equal(sem.Symbols.Single(s => s.Kind == HlslSymbolKind.Parameter).Declaration, sem.Bindings.Single(b => b.Span.Start == text.LastIndexOf("value", StringComparison.Ordinal)).Candidates.Single().Declaration);
    }
    [Theory]
    [InlineData("linear")]
    [InlineData("noperspective")]
    [InlineData("sample")]
    [InlineData("centroid noperspective")]
    public void InterpolationParametersKeepNamesAndBodies(string modifier)
    {
        string text = "float Probe(" + modifier + " float value) { return value; }";
        var parse = Parse(text); Assert.Empty(parse.Diagnostics);
        var function = Assert.Single(Nodes(parse.Root), n => n.Kind == HlslNodeKind.Function);
        Assert.Contains(function.Elements.OfType<HlslNode>(), n => n.Kind == HlslNodeKind.Block);
        var sem = HlslBinder.Bind(parse);
        var parameter = Assert.Single(sem.Symbols, s => s.Kind == HlslSymbolKind.Parameter);
        Assert.Equal("value", parameter.Name);
        Assert.Equal("float", parameter.Type.Name);
        var signature = sem.Symbols.Single(s => s.Kind == HlslSymbolKind.Function).FunctionSignature!;
        Assert.Equal(modifier.Split(' '), signature.Parameters.Single().Modifiers);
        Assert.DoesNotContain(sem.Bindings, b => modifier.Split(' ').Contains(b.Name));
        Assert.Equal(parameter, sem.Bindings.Single(b => b.Span.Start == text.LastIndexOf("value", StringComparison.Ordinal)).Candidates.Single());
    }
    [Theory]
    [InlineData("#if FEATURE\n", "\n#endif")]
    [InlineData("#if OUTER\n#if INNER\n", "\n#endif\n#endif")]
    public void BranchLocalLiteralNamedCastKeepsDefaultAndBodyWithoutTypeCertification(string prefix, string suffix)
    {
        string text = prefix + "float Probe(Payload value = (Payload)0) { return value.field; }" + suffix;
        var parse = Parse(text); Assert.Empty(parse.Diagnostics);
        var function = Assert.Single(Nodes(parse.Root), n => n.Kind == HlslNodeKind.Function);
        Assert.Contains(function.Elements.OfType<HlslNode>(), n => n.Kind == HlslNodeKind.Block);
        var sem = HlslBinder.Bind(parse);
        var parameter = Assert.Single(sem.Symbols, s => s.Kind == HlslSymbolKind.Parameter);
        Assert.Equal(parameter, sem.Bindings.Single(b => b.Span.Start == text.LastIndexOf("value", StringComparison.Ordinal)).Candidates.Single());
        Assert.Empty(parameter.Type.StructureCandidates);
        Assert.False(sem.Symbols.Single(s => s.Kind == HlslSymbolKind.Function).FunctionSignature!.IsComplete);
    }
    [Theory]
    [InlineData("static float if() { return 0; }")]
    [InlineData("Texture2D<float4> if();")]
    [InlineData("[tag] float if() { return 0; }")]
    public void OtherDeclarationEntrancesCannotNameFunctionsAfterControlKeywords(string text)
    {
        var parse = Parse(text);
        Assert.DoesNotContain(HlslBinder.Bind(parse).Symbols, s => s.Kind == HlslSymbolKind.Function && s.Name == "if");
    }
    [Fact]
    public void UppercaseMultilineCustomReturnTypeIsNotAssumedToBeMacro()
    {
        var parse = Parse("struct RESULT { float value; };\nRESULT\nBUILD(float value) { RESULT result; return result; }");
        Assert.Empty(parse.Diagnostics);
        Assert.Equal("BUILD", Assert.Single(HlslBinder.Bind(parse).Symbols, s => s.Kind == HlslSymbolKind.Function).Name);
    }
    [Fact]
    public void SeparateOpaqueLinesDoNotMakePrototypeButMultilineTypedDeclarationSurvives()
    {
        var parse = Parse("CBUFFER_END\nDECLARE_RESOURCE(texture);\nfloat\nReal(float value) { return value; }");
        var sem = HlslBinder.Bind(parse);
        Assert.Equal("Real", Assert.Single(sem.Symbols, s => s.Kind == HlslSymbolKind.Function).Name);
        Assert.Contains(Nodes(parse.Root), n => n.Kind == HlslNodeKind.Unknown);
    }
}
