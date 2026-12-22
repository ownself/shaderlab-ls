using System;
using System.IO;
using System.Linq;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class GuardedReferenceArityTests
    {
        [Theory]
        [InlineData("float f(){return 1;}", "f(1)", false)]
        [InlineData("float f(float x){return x;}", "f()", false)]
        [InlineData("float f(float x){return x;}", "f(1)", true)]
        [InlineData("float f(float x){return x;} float f(float x,float y){return y;}", "f(1)", true)]
        [InlineData("float f(float x){return x;} float f(int x){return x;}", "f(1)", true)]
        [InlineData("float f(float x){return x;} float f(float x,float y=1){return y;}", "f(1)", false)]
        [InlineData("float f(float x){return x;}", "f(,)", false)]
        [InlineData("float f(float x){return x;} float f(float x,...){return x;}", "f(1)", false)]
        [InlineData("#define ARGS 1,2\nfloat f(float x){return x;} float f(float x,float y){return y;}", "f(ARGS)", true)]
        [InlineData("float f(float x){return x;} float f(float x,float y=1){return y;}", "f(1,2)", false)]
        [InlineData("float f(float x){return x;} float f(float x,float y=1){return y;}", "f(1,2,3)", false)]
        public void OnlyCompleteFixedSignaturesSupplyNegativeEvidence(string definitions, string call, bool expectedCall)
        {
            string root = Path.Combine(Path.GetTempPath(), "reference-arity-" + Guid.NewGuid()); Directory.CreateDirectory(root);
            try
            {
                string text = definitions + " float use(){return " + call + ";}";
                string path = Path.Combine(root, "main.hlsl"), uri = new Uri(path).AbsoluteUri; File.WriteAllText(path, text);
                using var index = new OnDemandReferenceIndex(new WorkspaceFileProvider(new DocumentStore()),
                    new WorkspaceIndexConfiguration(new WorkspaceIndexScope(new[] { root }, Array.Empty<string>()), Array.Empty<string>(), true, true), new IncludeConfiguration(root));
                while (index.Step(default)) { }
                int offset = text.LastIndexOf(call, StringComparison.Ordinal);
                var result = index.Query(uri, offset, false, default);
                Assert.Equal(expectedCall ? new[] { offset } : Array.Empty<int>(), result.References.Select(r => r.Span.Start));
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
