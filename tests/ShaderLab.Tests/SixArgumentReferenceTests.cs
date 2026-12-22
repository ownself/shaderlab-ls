using System;
using System.IO;
using System.Linq;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class SixArgumentReferenceTests
    {
        [Theory]
        [InlineData("localScalar,globalA,globalC,localScalar,localScalar,globalFlag", true)]
        [InlineData("localScalar,globalA-globalB,globalC,localScalar,localScalar,globalFlag", true)]
        [InlineData("localScalar,globalA-globalB+1,globalC,localScalar,localScalar,globalFlag", true)]
        [InlineData("localScalar,globalA,globalC,vector.y,vector.y,globalFlag", true)]
        [InlineData("localScalar,globalA,globalC,v.vertex.y,o.uv.y,globalFlag", true)]
        [InlineData("localScalar,globalA,globalC,v.vertex.y,o.uv.y,globalFlag", false)]
        public void SixScalarArgumentsRequireSupportedExpressionEvidence(string arguments, bool proven)
        {
            string root = Path.Combine(Path.GetTempPath(), "six-argument-" + Guid.NewGuid()); Directory.CreateDirectory(root);
            try
            {
                string body = "float globalA; float globalB; float globalC; float globalFlag; struct Input{float4 vertex;}; struct Output{float2 uv;}; " +
                    "float2 Adjust(float f,float scale,float pos,float y,float uv,float flag){return float2(f,y);} " +
                    "float2 vertex(Input v){Output o; float localScalar=1; float4 vector; bool enabled=true; if(enabled){float2 r=Adjust(" + arguments + "); return r;} return float2(0,0);}";
                if (!proven) { body = "float2 Adjust(int f,int scale,int pos,int y,int uv,int flag){return float2(f,y);} " + body; }
                string text = "Shader \"Synthetic\" { SubShader { Pass { HLSLPROGRAM\n" + body + "\nENDHLSL\n} Pass { HLSLPROGRAM\n" + body + "\nENDHLSL\n} } }";
                string path = Path.Combine(root, "main.shader"), uri = new Uri(path).AbsoluteUri; File.WriteAllText(Path.Combine(root, "shared.hlsl"), "float2 Adjust(float a,float b,float c,float d,float e,float f,float g){return float2(a,b);}");
                text = text.Replace("HLSLPROGRAM\n", "HLSLPROGRAM\n#include \"shared.hlsl\"\n", StringComparison.Ordinal);
                File.WriteAllText(path, text);
                using var index = new OnDemandReferenceIndex(new WorkspaceFileProvider(new DocumentStore()),
                    new WorkspaceIndexConfiguration(new WorkspaceIndexScope(new[] { root }, Array.Empty<string>()), Array.Empty<string>(), true, true), new IncludeConfiguration(root));
                while (index.Step(default)) { }
                int firstDefinition = text.IndexOf("Adjust(float", StringComparison.Ordinal);
                int firstUse = text.IndexOf("Adjust", firstDefinition + 6, StringComparison.Ordinal);
                int secondDefinition = text.IndexOf("Adjust(float", firstUse + 6, StringComparison.Ordinal);
                int secondUse = text.LastIndexOf("Adjust", StringComparison.Ordinal);
                foreach (var pair in new[] { (firstDefinition, firstUse), (secondDefinition, secondUse) })
                {
                int definition = pair.Item1, use = pair.Item2;
                foreach (int anchor in new[] { definition, use })
                foreach (bool include in new[] { true, false })
                {
                    var result = index.Query(uri, anchor, include, default);
                    int[] expected = proven ? include ? new[] { definition, use } : new[] { use } : anchor == definition && include ? new[] { definition } : Array.Empty<int>();
                    Assert.Equal(expected, result.References.Select(r => r.Span.Start).OrderBy(x => x));
                    if (!proven)
                    {
                        Assert.Contains(index.RejectionDetails.Items, d => d.Stage == "bindingProof" && d.Uri == uri && d.Span!.Value.Start == use && d.Reason.Contains("status="));
                        Assert.DoesNotContain(index.RejectionDetails.Items, d => d.Reason.Contains("braceInitializer=true"));
                    }
                }
                }
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
