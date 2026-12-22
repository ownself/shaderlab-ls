using System;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.Preprocessing;
using ShaderLab.Workspaces;
using Xunit;
using Xunit.Abstractions;

namespace ShaderLab.Tests
{
    public sealed class SignatureUnityInvestigationTests
    {
        private readonly ITestOutputHelper output;
        public SignatureUnityInvestigationTests(ITestOutputHelper output) { this.output = output; }

        [Theory]
        [InlineData("complete", "f(1,2)", 2, 1, 0)]
        [InlineData("emptycomma", "f(,)", 2, 2, 0)]
        [InlineData("emptyclose", "f(,)", 3, 2, 1)]
        [InlineData("prefixclose", "f(1,)", 4, 2, 1)]
        [InlineData("restored", "f(1,2)", 2, 1, 0)]
        public void ConfiguredUnitySignatureState(
            string name, string call, int cursor, int candidateCount, int parameter)
        {
            // Optional local corpus: Unity includes followed by the two original f
            // prototypes (two/three int parameters) and exactly one f(1,2) call.
            // Unconfigured execution is not real-corpus acceptance.
            string? sourcePath = Environment.GetEnvironmentVariable("SHADERLAB_TEST_SIGNATURE_SOURCE");
            string? projectRoot = Environment.GetEnvironmentVariable("SHADERLAB_TEST_SIGNATURE_PROJECT_ROOT");
            string? directory = Environment.GetEnvironmentVariable("SHADERLAB_TEST_UNITY_INCLUDE");
            if (sourcePath == null || projectRoot == null || directory == null)
            {
                output.WriteLine("NOT RUN: configure signature source, project root and Unity include.");
                return;
            }
            Assert.True(File.Exists(sourcePath), sourcePath);
            Assert.True(Directory.Exists(projectRoot), projectRoot);
            Assert.True(Directory.Exists(directory), directory);
            byte[] diskBefore = File.ReadAllBytes(sourcePath);
            try
            {
                string original = File.ReadAllText(sourcePath);
                const string complete = "f(1,2)";
                int start = original.IndexOf(complete, StringComparison.Ordinal);
                Assert.True(start >= 0, "Snapshot must contain the complete call.");
                Assert.Equal(start, original.LastIndexOf(complete, StringComparison.Ordinal));
                string text = original.Substring(0, start) + call + original.Substring(start + complete.Length);
                int offset = start + cursor;
                string uri = new Uri(Path.GetFullPath(sourcePath)).AbsoluteUri;
                var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
                var analysis = new DocumentAnalysis(store.Get(uri)!);
                var capture = EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store),
                    new IncludeConfiguration(projectRoot, unityIncludeDirectory: directory), CancellationToken.None);
                var route = Assert.Single(analysis.RoutedEntries);
                var status = route.Analysis.Status;
                bool compatibility = route.CompatibilityAttempted;
                var budget = new GuardedCallBudget(CancellationToken.None);
                var query = SignatureCandidates.Query(route, uri, analysis.Source, offset, budget, CancellationToken.None);
                output.WriteLine($"case={name}; status={status}; sidecar={route.Analysis.IncompleteSignature != null}; " +
                    $"kind={query.Kind}; state={query.State}; coverage={query.Coverage}; work={budget.Work}; " +
                    $"completeCandidates={query.Candidates.Count}; incompleteCandidates={query.IncompleteCandidates.Count}; " +
                    $"limitations={string.Join(" | ", capture.Limitations)}");
                bool incomplete = call != complete;
                Assert.Equal(incomplete ? SignatureCandidateKind.IncompleteSlots : SignatureCandidateKind.CompleteCall, query.Kind);
                Assert.Equal(SignatureCandidateState.KnownCandidates, query.State);
                Assert.Equal(ArgumentRelationCoverage.Complete, query.Coverage);
                Assert.Equal(candidateCount, incomplete ? query.IncompleteCandidates.Count : query.Candidates.Count);
                Assert.Equal(parameter, query.ActiveParameter);
                var help = SignatureHelpProvider.Build(analysis, offset)!;
                Assert.NotNull(help); Assert.Equal(candidateCount, help.Signatures.Count);
                Assert.Null(help.ActiveSignature); Assert.Equal(parameter, help.ActiveParameter);
                Assert.All(help.Signatures, signature => {
                    Assert.Contains("Original declaration: " + uri + "@", signature.Documentation);
                    Assert.Contains("entry-local applicability condition #", signature.Documentation);
                    if (incomplete) { Assert.Contains("empty slots are not applicability evidence", signature.Documentation); }
                });
                Assert.Equal(status, route.Analysis.Status);
                Assert.Equal(compatibility, route.CompatibilityAttempted);
                Assert.True(capture.Snapshot.IsCurrent(CancellationToken.None));
            }
            finally
            {
                Assert.True(diskBefore.SequenceEqual(File.ReadAllBytes(sourcePath)),
                    "Acceptance must leave the source file unchanged.");
            }
        }
    }
}
