using System;
using System.IO;
using System.Linq;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class ReferenceSourceAdmissionTests
    {
        [Theory]
        [InlineData(false, -1)]
        [InlineData(false, 0)]
        [InlineData(false, 1)]
        [InlineData(true, -1)]
        [InlineData(true, 0)]
        [InlineData(true, 1)]
        [InlineData(true, -2059655)] // 37497 UTF-16 units
        public void ConfiguredAdmissionIsInclusiveAndPreservesProgramIdentity(bool performance, int delta)
        {
            string root = Path.Combine(Path.GetTempPath(), "source-admission-" + Guid.NewGuid());
            Directory.CreateDirectory(root);
            try
            {
                var config = new WorkspaceIndexConfiguration(new WorkspaceIndexScope(new[] { root }, Array.Empty<string>()), Array.Empty<string>(), performance, true);
                string body = "Shader \"X\" { SubShader { Pass { HLSLPROGRAM\nfloat same(){return 1;} float first(){return same();}\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat same(){return 2;} float second(){return same();}\nENDHLSL\n} } }";
                string text = body + "/*" + new string('x', config.SourceLimit + delta - body.Length - 4) + "*/";
                string path = Path.Combine(root, "main.shader"), uri = new Uri(path).AbsoluteUri;
                File.WriteAllText(path, text);
                var documents = new DocumentStore();
                var provider = new WorkspaceFileProvider(documents, config.SourceLimit);
                using var index = new OnDemandReferenceIndex(provider, config, new IncludeConfiguration(root));
                index.QueryBudgetMilliseconds = double.MaxValue;
                while (index.Step(default)) { }
                Assert.True(index.Completed);
                int[] sites = { text.IndexOf("same", StringComparison.Ordinal), text.IndexOf("same();", StringComparison.Ordinal), text.LastIndexOf("same(){", StringComparison.Ordinal), text.LastIndexOf("same();", StringComparison.Ordinal) };
                foreach (bool declaration in new[] { true, false })
                foreach (int anchor in sites)
                {
                    var result = index.Query(uri, anchor, declaration, default);
                    if (delta > 0)
                    {
                        Assert.Empty(result.References);
                        Assert.Contains(index.RejectionDetails.Items, d => d.Stage == "sourceAdmission" && d.Reason.Contains("units=" + text.Length) && d.Reason.Contains("limit=" + config.SourceLimit));
                        Assert.DoesNotContain(index.RejectionDetails.Items, d => d.Stage == "candidateSelection");
                    }
                    else
                    {
                        int owner = anchor < sites[2] ? 0 : 2;
                        Assert.Equal(sites.Skip(owner + (declaration ? 0 : 1)).Take(declaration ? 2 : 1), result.References.OrderBy(r => r.Span.Start).Select(r => r.Span.Start));
                        Assert.All(result.References, r => { Assert.Equal(uri, r.Uri); Assert.Equal(4, r.Span.Length); });
                    }
                }
                index.Refresh(default);
                while (index.Step(default)) { }
                Assert.True(index.Completed);
                var refreshed = index.Query(uri, sites[0], true, default);
                Assert.Equal(delta > 0 ? 0 : 2, refreshed.References.Count);
                if (delta > 0) { Assert.Contains(index.RejectionDetails.Items, d => d.Stage == "sourceAdmission"); }
                // Overlay admission uses the same explicit cap; the default local policy stays 32 Ki.
                documents.Open(uri, "shaderlab", text, 1);
                Assert.False(index.IsCurrent(default));
                var localProvider = new WorkspaceFileProvider(documents);
                var file = localProvider.Read(path)!;
                var analysis = new DocumentAnalysis(documents.Get(uri)!, default, true);
                var local = new CurrentDocumentReferences(file, analysis, localProvider, new IncludeConfiguration(root), sites[0], true, default, config.SourceLimit);
                Assert.Equal(delta > 0 ? 0 : 2, local.Result.References.Count);
                if (delta > 0) { Assert.Contains(local.RejectionDetails.Items, d => d.Stage == "sourceAdmission"); }
                documents.Close(uri);
                File.WriteAllText(path, text.Replace("return 1", "return 3"));
                Assert.False(index.IsCurrent(default));
                Assert.Equal(ReferenceQueryState.Stale, index.Query(uri, sites[0], true, default).State);
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
