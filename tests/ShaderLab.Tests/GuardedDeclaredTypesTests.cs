using System;
using System.IO;
using System.Linq;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class GuardedDeclaredTypesTests
    {
        [Theory]
        [InlineData("struct A{float x;}; struct B{A field;};", true)]
        [InlineData("#include \"prior.hlsl\"\nstruct B{A field;};", true)]
        [InlineData("#include \"prior.hlsl\"\n#include \"prior.hlsl\"\nstruct B{A field;};", false)]
        [InlineData("struct A{float x;}; struct B{A field[2];};", true)]
        [InlineData("struct A{float x;}; struct B{A field;}; struct C{B nested;};", true)]
        [InlineData("struct B{A field;}; struct A{float x;};", false)]
        [InlineData("struct B{Missing field;};", false)]
        [InlineData("struct B{B field;};", false)]
        [InlineData("struct A{B field;}; struct B{A field;};", false)]
        [InlineData("struct A{float x;}; struct A{float y;}; struct B{A field;};", false)]
        [InlineData("#if defined(PICK)\nstruct A{float x;};\n#else\nstruct A{float y;};\n#endif\nstruct B{A field;};", true)]
        [InlineData("#if defined(PICK)\nstruct A{float x;};\n#endif\nstruct B{A field;};", false)]
        [InlineData("#if defined(PICK)\nstruct A{float x;};\nstruct B{A field;};\n#endif\n", true)]
        [InlineData("struct A{float x;}; struct B{A field[];};", false)]
        public void NamedFieldProofControlsExactIndependentFunctionReferences(string prefix, bool admitted)
        {
            string root = Path.Combine(Path.GetTempPath(), "declared-types-" + Guid.NewGuid()); Directory.CreateDirectory(root);
            try
            {
                string text = prefix + "\nfloat independent(){return 1;} float caller(){return independent();}";
                string path = Path.Combine(root, "main.hlsl"), uri = new Uri(path).AbsoluteUri;
                File.WriteAllText(path, text);
                File.WriteAllText(Path.Combine(root, "prior.hlsl"), "struct A{float x;};");
                var config = new WorkspaceIndexConfiguration(new WorkspaceIndexScope(new[] { root }, Array.Empty<string>()), Array.Empty<string>(), true, true);
                using var index = new OnDemandReferenceIndex(new WorkspaceFileProvider(new DocumentStore()), config, new IncludeConfiguration(root));
                while (index.Step(default)) { }
                int definition = text.IndexOf("independent", StringComparison.Ordinal), use = text.LastIndexOf("independent", StringComparison.Ordinal);
                foreach (int anchor in new[] { definition, use })
                foreach (bool include in new[] { true, false })
                {
                    var result = index.Query(uri, anchor, include, default);
                    Assert.Equal(admitted ? include ? new[] { definition, use } : new[] { use } : Array.Empty<int>(), result.References.Select(r => r.Span.Start).OrderBy(x => x));
                    Assert.All(result.References, r => { Assert.Equal(uri, r.Uri); Assert.Equal(11, r.Span.Length); });
                    Assert.NotEqual(ReferenceQueryState.Complete, result.State);
                }
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
