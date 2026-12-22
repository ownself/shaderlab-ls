using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Preprocessing;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class ProgramMetadataTraceTests
    {
        private readonly Xunit.Abstractions.ITestOutputHelper output;
        public ProgramMetadataTraceTests(Xunit.Abstractions.ITestOutputHelper output) { this.output = output; }
        private static GuardedDirectiveObservation Event(string uri = "file:///header.hlsl", string instance = "entry:0", int start = 0)
        {
            var conditions = new PresenceConditions();
            return new GuardedDirectiveObservation(uri, new TextSpan(start, 10), instance, "define", "", conditions, conditions.True, true, false);
        }
        [Fact]
        public void InternedIdentityIsExactAndBudgetsAreCumulativeAtBoundary()
        {
            var trace = new ProgramMetadataTrace(default, maximumEvents: 2);
            var first = trace.Add(Event(), true, 1); long strings = trace.StringUnits;
            var second = trace.Add(Event(), true, 2);
            Assert.Equal(first, second); Assert.Equal(strings, trace.StringUnits); Assert.Equal(32, trace.RecordUnits);
            var error = Assert.Throws<ProgramMetadataTrace.BudgetExceeded>(() => trace.Add(Event(), true, 2));
            Assert.Contains("stage=events,pass=2,events=3/2", error.Message);
            Assert.True(error.Message.Length < 256);
            var baseline = new[] { first };
            Assert.True(trace.Same(baseline, new[] { second }));
            var alternate = new ProgramMetadataTrace(default);
            var a = alternate.Add(Event(), true, 1);
            foreach (var changed in new[] { alternate.Add(Event(start: 1), true, 2), alternate.Add(Event(instance: "different"), true, 2), alternate.Add(Event(), false, 2), alternate.Add(Event(uri: "file:///other.hlsl"), true, 2) })
            { Assert.False(alternate.Same(new[] { a }, new[] { changed })); }
            var measured = new ProgramMetadataTrace(default); measured.Add(Event(), true, 1);
            var exact = new ProgramMetadataTrace(default, maximumUnits: (int)(measured.StringUnits + measured.RecordUnits));
            exact.Add(Event(), true, 1);
            Assert.Throws<ProgramMetadataTrace.BudgetExceeded>(() => exact.Add(Event(), true, 2));
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => new ProgramMetadataTrace(cancellation.Token).Add(Event(), true, 1));
        }
        [Fact]
        public void ProductionEventBoundaryIsFiniteAndCancellationCannotCompareTraces()
        {
            var trace = new ProgramMetadataTrace(default);
            var observation = Event();
            for (int i = 0; i < ProgramMetadataTrace.MaximumEvents; i++) { trace.Add(observation, true, i < 8192 ? 1 : 2); }
            Assert.Equal(16384, trace.Events);
            var error = Assert.Throws<ProgramMetadataTrace.BudgetExceeded>(() => trace.Add(observation, true, 2));
            Assert.Contains("stage=events,pass=2,events=16385/16384", error.Message);
            using var cancellation = new CancellationTokenSource();
            var cancelled = new ProgramMetadataTrace(cancellation.Token);
            var item = cancelled.Add(observation, true, 1); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => cancelled.Same(new[] { item }, new[] { item }));
        }
        [Fact]
        public void SixtyHeadersAndThousandsOfDirectivesRetainExactReferencesWithCompactTrace()
        {
            string root = Path.Combine(Path.GetTempPath(), "metadata-measured-" + Guid.NewGuid());
            // Long legitimate shared URI prefix reproduces v4 repeated-string amplification.
            root = Path.Combine(root, new string('p', 100), new string('q', 80)); Directory.CreateDirectory(root);
            try
            {
                for (int i = 0; i < 60; i++)
                { File.WriteAllText(Path.Combine(root, "header" + i + ".hlsl"), "#pragma once\n" + string.Concat(Enumerable.Range(0, 80).Select(j => "#define VALUE_" + i + "_" + j + " 1\n"))); }
                string text = string.Concat(Enumerable.Range(0, 60).Select(i => "#include \"header" + i + ".hlsl\"\n")) + "#pragma multi_compile _ FEATURE\nfloat helper(){return 1;} float use(){return helper();}";
                string path = Path.Combine(root, "main.hlsl"), uri = new Uri(path).AbsoluteUri;
                var store = new DocumentStore(); store.Open(uri, "hlsl", text, 1);
                var provider = new WorkspaceFileProvider(store); var config = new IncludeConfiguration(root, analysisVariant: EditorAnalysisVariant.Editor);
                var source = ShaderLab.Syntax.Hlsl.HlslSource.FromDocument(store.Get(uri)!.Snapshot);
                var measured = new ProgramMetadataTrace(default); var traces = new List<ProgramMetadataTrace.Item>[2];
                for (int pass = 1; pass <= 2; pass++)
                {
                    traces[pass - 1] = new();
                    int currentPass = pass;
                    var result = ProgramMetadataPreprocessor.Run(new[] { source }, uri, provider, config, new DependencySnapshot(provider), config.Profile.InitialMacros.Concat(config.Variant.InitialMacros()), default,
                        o => traces[currentPass - 1].Add(measured.Add(o, o.Conditions.IsSatisfiable(o.Active) != false, currentPass)));
                    Assert.Equal(GuardedAnalysisStatus.Accepted, result.Status);
                }
                Assert.True(measured.Same(traces[0], traces[1]));
                Assert.True(measured.Events > 8192);
                Assert.True(measured.Events < ProgramMetadataTrace.MaximumEvents);
                output.WriteLine(measured.Counters("complete", 2) + ",v4RepeatedUnits=" + measured.RepeatedUnits);
                Assert.True(measured.RepeatedUnits > ProgramMetadataTrace.MaximumUnits);
                Assert.True(measured.StringUnits + measured.RecordUnits < ProgramMetadataTrace.MaximumUnits);
                var file = provider.Read(path)!;
                int definition = text.IndexOf("helper", StringComparison.Ordinal), use = text.LastIndexOf("helper", StringComparison.Ordinal);
                foreach (int anchor in new[] { definition, use })
                foreach (bool declaration in new[] { false, true })
                {
                    var query = new CurrentDocumentReferences(file, new DocumentAnalysis(store.Get(uri)!, default, true), provider, config, anchor, declaration, default, onDemand: true);
                    Assert.Equal(declaration ? new[] { definition, use } : new[] { use }, query.Result.References.Select(r => r.Span.Start).Order());
                    Assert.All(query.Result.References, r => { Assert.Equal(uri, r.Uri); Assert.Equal(6, r.Span.Length); });
                }
            }
            finally { Directory.Delete(Path.GetFullPath(Path.Combine(root, "..", "..")), true); }
        }
    }
}
