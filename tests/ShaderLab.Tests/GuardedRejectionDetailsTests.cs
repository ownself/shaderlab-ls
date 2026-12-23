using System;
using System.IO;
using System.Linq;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Preprocessing;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class GuardedRejectionDetailsTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void OrdinaryIdentifiersDoNotConsumeMacroBindingQuota(bool macro)
        {
            string fields = string.Join(" ", Enumerable.Range(0, 70).Select(i => "float SecretField" + i + ";"));
            string text = macro ? "#define FIELDS " + fields + "\nstruct S { FIELDS };" : fields;
            const string uri = "file:///synthetic.hlsl";
            var input = GuardedPreprocessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), uri);
            var fragment = input.Output.Fragments.First();
            var result = GuardedExpansion.Expand(fragment, input.Macros, input.Conditions);
            Assert.Equal(GuardedAnalysisStatus.Accepted, result.Status);
            Assert.Empty(result.RejectionDetails);
            var expanded = Assert.Single(result.Alternatives);
            Assert.Equal(70, expanded.Tokens.Count(t => t.Text.StartsWith("SecretField", StringComparison.Ordinal)));
            Assert.Equal(GuardedAnalysisStatus.Accepted, GuardedStructure.Build(input).Status);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ScanAndRealMacroBindingBudgetsRemainFinite(bool scan)
        {
            string text = scan ? string.Join(" ", Enumerable.Repeat("ordinary", 6000)) :
                string.Concat(Enumerable.Range(0, 65).Select(i => "#define M" + i + " 1\n")) + string.Join(" ", Enumerable.Range(0, 65).Select(i => "M" + i));
            var input = GuardedPreprocessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "file:///bounded.hlsl");
            var result = GuardedExpansion.Expand(input.Output.Fragments.Last(), input.Macros, input.Conditions);
            Assert.Equal(GuardedAnalysisStatus.BudgetExceeded, result.Status);
            Assert.Contains(result.RejectionDetails, d => d.Reason.Contains(scan ? "quota=identifierScans, consumed=10001, limit=10000" : "quota=selectedMacroBindings, consumed=65, limit=64"));
            Assert.Empty(result.Alternatives);
        }
        [Fact]
        public void ConditionalAlternativesRemainBoundedAndReportAttemptedAdmission()
        {
            string definitions = string.Concat(Enumerable.Range(0, 6).Select(i => "#if defined(PICK" + i + ")\n#define M" + i + " 1\n#else\n#define M" + i + " 2\n#endif\n"));
            string text = definitions + "M0 M1 M2 M3 M4 M5";
            var input = GuardedPreprocessor.Process(HlslSource.FromDocument(new TextSnapshot(text, 1)), "file:///alternatives.hlsl");
            var result = GuardedExpansion.Expand(input.Output.Fragments.Last(), input.Macros, input.Conditions);
            Assert.Equal(GuardedAnalysisStatus.BudgetExceeded, result.Status);
            Assert.Contains(result.RejectionDetails, d => d.Reason.Contains("quota=alternatives, consumed=33, limit=32"));
            Assert.Empty(result.Alternatives);
        }
        [Theory]
        [InlineData("MissingType hidden;", 0, 1)]
        public void StructRejectionRetainsPhysicalEvidenceAndRejectsUnrelatedFunction(string member, int methods, int unknown)
        {
            string root = Path.Combine(Path.GetTempPath(), "rejection-details-" + Guid.NewGuid()); Directory.CreateDirectory(root);
            try
            {
                string prefix = member == "A hidden;" ? "struct A { float value; }; " : "";
                string text = prefix + "struct S { " + member + " }; float independent(){return 1;} float caller(){return independent();}";
                string path = Path.Combine(root, "main.hlsl"), uri = new Uri(path).AbsoluteUri;
                File.WriteAllText(path, text);
                var provider = new WorkspaceFileProvider(new DocumentStore());
                var config = new WorkspaceIndexConfiguration(new WorkspaceIndexScope(new[] { root }, Array.Empty<string>()), Array.Empty<string>(), true, true);
                using var index = new OnDemandReferenceIndex(provider, config, new IncludeConfiguration(root));
                while (index.Step(default)) { }
                var result = index.Query(uri, text.IndexOf("independent", StringComparison.Ordinal), true, default);
                Assert.Empty(result.References);
                var detail = Assert.Single(index.RejectionDetails.Items, d => d.Stage == "structMember");
                Assert.Contains("methods=" + methods + ", unknownTypes=" + unknown, detail.Reason);
                Assert.DoesNotContain("hidden", detail.Reason);
                Assert.DoesNotContain("MissingType", detail.Reason);
                Assert.Equal(uri, detail.Uri);
                Assert.Equal(text.IndexOf("hidden", StringComparison.Ordinal), detail.Span!.Value.Start);
                Assert.Equal(6, detail.Span.Value.Length);
                Assert.Contains(index.RejectionDetails.Items, d => d.Stage == "structScope" && d.Uri == uri && d.Span!.Value.Start == prefix.Length);
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void StructMemberMethodsAreAdmittedForDefinitionHoverCompletionAndUnrelatedFunctions()
        {
            string root = Path.Combine(Path.GetTempPath(), "struct-methods-" + Guid.NewGuid()); Directory.CreateDirectory(root);
            try
            {
                string text =
                    "struct UnityTexture2D\n" +
                    "{\n" +
                    "    float4 texelSize;\n" +
                    "    float4 Sample(float2 uv) { return texelSize; }\n" +
                    "};\n" +
                    "float independent() { return 1.0; }\n" +
                    "float4 use(UnityTexture2D t, float2 uv)\n" +
                    "{\n" +
                    "    float x = independent();\n" +
                    "    return t.Sample(uv) + t.texelSize + x;\n" +
                    "}\n";
                string path = Path.Combine(root, "main.hlsl"), uri = new Uri(path).AbsoluteUri;
                File.WriteAllText(path, text);
                var documents = new DocumentStore();
                documents.Open(uri, "hlsl", text, 1);
                var host = new DocumentAnalysis(documents.Get(uri)!);
                var provider = new WorkspaceFileProvider(documents);
                EntryDependencies.Capture(host, provider, new IncludeConfiguration(root), default);

                var route = Assert.Single(host.RoutedEntries);
                Assert.Equal(GuardedAnalysisStatus.Accepted, route.Analysis.Status);
                Assert.Contains(route.Analysis.Members, m => m.Symbol.Name == "Sample" && m.Symbol.Kind == ShaderLab.Semantics.HlslSymbolKind.Function);
                Assert.Contains(route.Analysis.Members, m => m.Symbol.Name == "texelSize" && m.Symbol.Kind == ShaderLab.Semantics.HlslSymbolKind.Field);

                // Definition & Hover on struct member method t.Sample
                int callOffset = text.IndexOf("t.Sample", StringComparison.Ordinal) + 2;
                var defs = ShaderLab.LanguageServer.Features.HlslFeatureProvider.Definitions(host, callOffset);
                var def = Assert.Single(defs);
                Assert.Equal(3, def.Range.Start.Line);
                var hover = ShaderLab.LanguageServer.Features.HlslFeatureProvider.Hover(host, callOffset);
                Assert.NotNull(hover);
                Assert.Contains("Sample", hover!.Contents.Value);

                // Member completion after t. includes both field (Kind=5) and method (Kind=2)
                var completion = ShaderLab.LanguageServer.Features.HlslFeatureProvider.CompletionWithStatus(host, callOffset);
                Assert.Contains(completion.Items, i => i.Label == "Sample" && i.Kind == 2);
                Assert.Contains(completion.Items, i => i.Label == "texelSize" && i.Kind == 5);

                // Unrelated function definition in the same file remains unaffected
                int indepCall = text.LastIndexOf("independent", StringComparison.Ordinal);
                var indepDefs = ShaderLab.LanguageServer.Features.HlslFeatureProvider.Definitions(host, indepCall);
                Assert.Single(indepDefs);

                // Diagnostics produce zero false-positive missing-field errors on t.Sample
                var diags = ShaderLab.LanguageServer.Features.DiagnosticsProvider.Build(host);
                Assert.Empty(diags.Diagnostics);
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
