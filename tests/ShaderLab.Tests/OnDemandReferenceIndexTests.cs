using System;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class OnDemandReferenceIndexTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "on-demand-references-" + Guid.NewGuid());
        private readonly DocumentStore documents = new();
        public OnDemandReferenceIndexTests() { Directory.CreateDirectory(root); }
        public void Dispose() { Directory.Delete(root, true); }
        private string Write(string name, string text) { string path = Path.Combine(root, name); File.WriteAllText(path, text); return path; }
        private static string UriFor(string path) => new Uri(path).AbsoluteUri;
        private static string Program(string body) => "Shader \"X\" { SubShader { Pass { HLSLPROGRAM\n" + body + "\nENDHLSL\n} } }";
        private WorkspaceIndexConfiguration Configuration() => new(new WorkspaceIndexScope(new[] { root }, Array.Empty<string>()), Array.Empty<string>(), onDemand: true);
        private OnDemandReferenceIndex Discover(IncludeConfiguration? includes = null)
        {
            var index = new OnDemandReferenceIndex(new WorkspaceFileProvider(documents), Configuration(), includes ?? new IncludeConfiguration(root));
            index.QueryBudgetMilliseconds = double.MaxValue;
            int steps = 0;
            while (index.Step(default)) { Assert.True(++steps < 10000); }
            Assert.True(index.Completed);
            Assert.Equal(0, index.Builds); // No DocumentAnalysis, preprocessing or binding at startup.
            Assert.Equal(0, index.CacheCount);
            return index;
        }
        private static void Exact(WorkspaceReferenceResult result, params (string Uri, int Start, int Length)[] sites)
        {
            Assert.Equal(sites.OrderBy(s => s.Uri).ThenBy(s => s.Start), result.References.Select(r => (r.Uri, r.Span.Start, r.Span.Length)).OrderBy(s => s.Uri).ThenBy(s => s.Start));
            Assert.Equal(result.References.Count, result.References.Select(r => (r.Uri, r.Span)).Distinct().Count());
            Assert.Equal(ReferenceQueryState.Partial, result.State);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SharedAnchorDeclarationFilterMatrixConverges(bool reverse)
        {
            string text = "Shader \"X\" { SubShader { HLSLINCLUDE\nfloat shared(){return 1;}\nENDHLSL\n" +
                "Pass { HLSLPROGRAM\nfloat a(){return shared();}\nENDHLSL\n} " +
                "Pass { HLSLPROGRAM\nfloat b(){return shared();}\nENDHLSL\n} } }";
            string path = Write("matrix.shader", text), uri = UriFor(path);
            int[] anchors = { text.IndexOf("shared", StringComparison.Ordinal), text.IndexOf("shared();", StringComparison.Ordinal), text.LastIndexOf("shared();", StringComparison.Ordinal) };
            for (int i = 0; i < 10; i++) { Write("evict" + i + ".hlsl", "float shared(){return 2;} float x(){return shared();}"); }
            for (int i = 0; i < 175; i++)
            { Write("unknown" + i + ".hlsl", "#define HEADER \"unavailable.hlsl\"\n#include HEADER\nfloat shared();\n"); }
            using var index = Discover(); index.MaximumQueryBuilds = 1; index.QueryBudgetMilliseconds = 0;
            foreach (bool include in reverse ? new[] { false, true, false } : new[] { true, false })
            {
                index.Refresh(default); while (index.Step(default)) { }
                foreach (int anchor in reverse ? anchors.Reverse() : anchors)
                {
                    for (int i = 0; i < 10; i++) { index.Query(UriFor(Path.Combine(root, "evict" + i + ".hlsl")), 6, include, default); }
                    WorkspaceReferenceResult result = null!;
                    for (int repeat = 0; repeat < 4; repeat++)
                    {
                        result = index.Query(uri, anchor, include, default);
                        Assert.InRange(index.Rejections["newContextsThisRequest"], 0, 1);
                    }
                    // Speculative unknown consumers may remain deferred; known owners
                    // must nevertheless have contributed their exact sites.
                    Assert.True(index.Rejections["candidateOwnerCount"] > 170);
                    Exact(result, anchors.Skip(include ? 0 : 1).Select(a => (uri, a, 6)).ToArray());
                }
            }
        }
        [Fact]
        public void RetainedInputAccountingIncludesMissingAndDirectoryObservations()
        {
            var provider = new WorkspaceFileProvider(documents);
            var snapshot = new DependencySnapshot(provider);
            string missing = Path.Combine(root, "missing.hlsl");
            Assert.Null(snapshot.Read(missing));
            snapshot.CaptureFileSystemEntries(root);
            var retained = snapshot.RetainedInputs();
            Assert.Empty(retained.Sources);
            Assert.True(retained.MetadataUnits >= missing.Length + root.Length + 2);
            Write("missing.hlsl", "float x;");
            Assert.False(snapshot.IsCurrent());
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AggregateChargesDistinctDependencySnapshotsAndRejectsAdmissionAtomically(bool noSites)
        {
            string header = "float shared(){return 1;}\n" + new string(' ', 100000);
            string headerPath = Write("large.hlsl", header);
            for (int i = 0; i < 16; i++)
                Write("consumer" + i + ".hlsl", "#include \"large.hlsl\"\n" + (noSites ? "float unused(float shared){return 0;}" : "float use(){return shared();}"));
            using var index = Discover(); index.MaximumQueryBuilds = 1;
            index.MaximumAggregateSourceUnits = 1200000;
            for (int i = 0; i < 24; i++)
            {
                var result = index.Query(UriFor(headerPath), 6, true, default);
                Assert.Equal(ReferenceQueryState.Partial, result.State);
                Assert.InRange(index.Rejections["aggregateRetainedSourceUnits"], 0, 1200000);
            }
            Assert.True(index.Evictions > 0);
            Assert.Contains(index.RejectionDetails.Items, d => d.Stage == "aggregateAdmission");
            Assert.InRange(index.Rejections["aggregateProcessedPrograms"], 8, 13);
            File.WriteAllText(headerPath, header.Replace("return 1", "return 2", StringComparison.Ordinal));
            Assert.False(index.IsCurrent(default));
            Assert.Equal(ReferenceQueryState.Stale, index.Query(UriFor(headerPath), 6, true, default).State);
            index.MaximumAggregateSourceUnits = 1;
            index.Refresh(default); while (index.Step(default)) { }
            Assert.Empty(index.Query(UriFor(headerPath), 6, true, default).References);
            Assert.Equal(0, index.Rejections["aggregateProcessedPrograms"]);
            Assert.Equal(0, index.Rejections["aggregateRetainedSourceUnits"]);
        }
        [Fact]
        public void TargetedSameNameProofCapKeepsDeclarationAndReportsPartial()
        {
            string text = "float target(){return 1;}\n" + string.Concat(Enumerable.Range(0, 520).Select(i => "float f" + i + "(){return target();}\n"));
            string path = Write("cap.hlsl", text);
            using var index = Discover();
            var result = index.Query(UriFor(path), text.IndexOf("target", StringComparison.Ordinal), true, default);
            Assert.Equal(ReferenceQueryState.Partial, result.State);
            Assert.Contains(result.References, r => r.Uri == UriFor(path) && r.Span.Start == text.IndexOf("target", StringComparison.Ordinal));
            Assert.Contains(index.RejectionDetails.Items, d => d.Reason.Contains("Binding proof cap exceeded", StringComparison.Ordinal));
        }
        [Fact]
        public void TargetedMacroAliasDoesNotInventPhysicalReference()
        {
            const string text = "#define ALIAS target\nfloat target(){return 1;}\nfloat use(){return ALIAS();}\n";
            string path = Write("macro.hlsl", text);
            using var index = Discover();
            Assert.Empty(index.Query(UriFor(path), text.LastIndexOf("ALIAS", StringComparison.Ordinal), true, default).References);
            var result = index.Query(UriFor(path), text.IndexOf("target(){", StringComparison.Ordinal), true, default);
            Exact(result, (UriFor(path), text.IndexOf("target(){", StringComparison.Ordinal), 6));
            Assert.Contains(index.RejectionDetails.Items, d => d.Stage == "postings");
        }
        [Fact]
        public void TargetedBindingsSurviveEarlierProofWorkAndQuerySwitches()
        {
            string header = "float seed;\n" + string.Concat(Enumerable.Range(0, 600).Select(i => "float v" + i + "=seed;\n")) +
                "float target(){return 1;}\nfloat other(){return 2;}\n";
            string headerPath = Write("shared.hlsl", header);
            string text = "#include \"shared.hlsl\"\nfloat use(){return target()+other();}\n";
            string path = Write("main.hlsl", text);
            using var index = Discover();
            foreach (string name in new[] { "target", "target", "other", "target" })
            {
                foreach (bool atDeclaration in new[] { true, false })
                {
                    var result = index.Query(UriFor(atDeclaration ? headerPath : path), (atDeclaration ? header : text).IndexOf(name, StringComparison.Ordinal), true, default);
                    Exact(result, (UriFor(headerPath), header.IndexOf(name, StringComparison.Ordinal), name.Length),
                        (UriFor(path), text.IndexOf(name, StringComparison.Ordinal), name.Length));
                }
            }
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SharedIncludeConsumersKeepExactSetsOrDependencyRejection(bool missingInclude)
        {
            Write("types.hlsl", "#ifndef TYPES_INCLUDED\n#define TYPES_INCLUDED\nfloat scale;\n#endif\n");
            Write("common.hlsl", "#include \"types.hlsl\"\n" + string.Join("\n", Enumerable.Range(0, 6000).Select(i => "float v;")));
            string text = "Shader \"X\" { SubShader { HLSLINCLUDE\n#include \"common.hlsl\"\nfloat shared(){return 1;}\nENDHLSL\n" +
                "Pass { HLSLPROGRAM\nfloat a(){return shared();}\nENDHLSL\n} " +
                "Pass { HLSLPROGRAM\nfloat b(){return shared();}\nENDHLSL\n} } }";
            if (missingInclude) { File.Delete(Path.Combine(root, "types.hlsl")); }
            string path = Write("budget.shader", text);
            using var index = Discover();
            var result = index.Query(UriFor(path), text.IndexOf("shared", StringComparison.Ordinal), true, default);
            Assert.Equal(ReferenceQueryState.Partial, result.State);
            if (missingInclude)
            {
                Assert.Empty(result.References);
                Assert.Contains(index.RejectionDetails.Items, d => d.Stage == "preprocessing" && d.Reason.Contains("DependencyFailure", StringComparison.Ordinal));
            }
            else
            {
                Exact(result, (UriFor(path), text.IndexOf("shared", StringComparison.Ordinal), 6),
                    (UriFor(path), text.IndexOf("shared();", StringComparison.Ordinal), 6),
                    (UriFor(path), text.LastIndexOf("shared();", StringComparison.Ordinal), 6));
            }
            Assert.True(index.RejectionDetails.Items.Count <= 16);
            Assert.All(index.RejectionDetails.Items, d => Assert.True(d.Reason.Length <= 256));
        }
        [Theory]
        [InlineData("#define FAIL 0\n", false, null)]
        [InlineData("#define FAIL 1\n", true, "true")]
        [InlineData("", true, "predicate#")]
        public void SharedOwnersTraceDependencyConditionalError(string seed, bool rejected, string? condition)
        {
            string dependency = seed + "#if FAIL\n#error PRIVATE_ERROR_BODY\n#endif\n";
            string dependencyUri = UriFor(Write("failure.hlsl", dependency));
            string text = "Shader \"X\" { SubShader { HLSLINCLUDE\n#include \"failure.hlsl\"\nfloat shared(){return 1;}\nENDHLSL\n" +
                "Pass { HLSLPROGRAM\nfloat a(){return shared();}\nENDHLSL\n} " +
                "Pass { HLSLPROGRAM\nfloat b(){return shared();}\nENDHLSL\n} } }";
            string uri = UriFor(Write("shared.shader", text));
            using var index = Discover();
            var result = index.Query(uri, text.IndexOf("shared", StringComparison.Ordinal), true, default);
            Assert.Equal(rejected ? ReferenceQueryState.UnresolvedTarget : ReferenceQueryState.Partial, result.State);
            if (!rejected)
            {
                Assert.Equal(3, result.References.Count);
                Assert.Empty(index.RejectionDetails.Items);
                return;
            }
            Assert.Empty(result.References);
            var detail = Assert.Single(index.RejectionDetails.Items, d => d.FailureKind == "CompilerError");
            Assert.Equal(dependencyUri, detail.Uri);
            Assert.Equal(dependency.IndexOf("#error", StringComparison.Ordinal), detail.Span!.Value.Start);
            Assert.True(detail.Span.Value.Length > 0);
            Assert.StartsWith(condition!, detail.Condition);
            Assert.DoesNotContain("PRIVATE_ERROR_BODY", System.Text.Json.JsonSerializer.Serialize(index.RejectionDetails.Items));
        }
        [Fact]
        public void ConditionalTraceIsQueryScopedAndSurvivesFailingCacheHits()
        {
            string dependency = Write("failure.hlsl", "#if 1\n#error PRIVATE_BODY\n#endif\n");
            string text = Program("#include \"failure.hlsl\"\nfloat shared(){return 1;}");
            string uri = UriFor(Write("failed.shader", text));
            string clean = Program("float unrelated(){return 1;}");
            string cleanUri = UriFor(Write("clean.shader", clean));
            using var index = Discover();
            int offset = text.IndexOf("shared", StringComparison.Ordinal);
            index.Query(uri, offset, true, default);
            var details = index.RejectionDetails.Items.ToArray();
            Assert.Contains(details, d => d.FailureKind == "CompilerError");
            int builds = index.Builds;
            index.Query(uri, offset, true, default);
            Assert.Equal(builds, index.Builds);
            Assert.True(index.Hits > 0);
            Assert.Equal(details, index.RejectionDetails.Items);
            index.Query(cleanUri, clean.IndexOf("unrelated", StringComparison.Ordinal), true, default);
            Assert.Empty(index.RejectionDetails.Items);
            index.Query(uri, offset, true, default);
            Assert.Equal(details, index.RejectionDetails.Items);
            File.WriteAllText(dependency, "#if 0\n#error PRIVATE_BODY\n#endif\n");
            index.Refresh(default); while (index.Step(default)) { }
            Assert.Empty(index.RejectionDetails.Items);
            Assert.Single(index.Query(uri, offset, true, default).References);
            Assert.Empty(index.RejectionDetails.Items);
        }
        [Fact]
        public void ConditionalTraceRetainedAggregateClearsOnDependencyRefresh()
        {
            string shared = "float shared(){return 1;}";
            string uri = UriFor(Write("shared.hlsl", shared));
            string failure = Write("failure.hlsl", "#if 1\n#error PRIVATE_BODY\n#endif\n");
            Write("consumer.shader", Program("#include \"shared.hlsl\"\n#include \"failure.hlsl\"\nfloat use(){return shared();}"));
            using var index = Discover();
            index.Query(uri, 6, true, default);
            Assert.Contains(index.RejectionDetails.Items, d => d.FailureKind == "CompilerError");
            int builds = index.Builds;
            index.Query(uri, 6, true, default);
            Assert.Equal(builds, index.Builds);
            Assert.Contains(index.RejectionDetails.Items, d => d.FailureKind == "CompilerError");
            File.WriteAllText(failure, "#if 0\n#error PRIVATE_BODY\n#endif\n");
            index.Refresh(default); while (index.Step(default)) { }
            Assert.Equal(2, index.Query(uri, 6, true, default).References.Count);
            Assert.Empty(index.RejectionDetails.Items);
        }
        [Fact]
        public void ProgramTargetKeepsExactReferenceCoordinates()
        {
            string text = Program("#pragma target 4.5\n#if defined(DOTS_INSTANCING_ON) && SHADER_TARGET < 45\n#error low\n#endif\nfloat target(){return 1;}\nfloat use(){return target();}");
            string uri = UriFor(Write("target.shader", text));
            using var index = Discover();
            Exact(index.Query(uri, text.IndexOf("float target", StringComparison.Ordinal) + 6, true, default),
                (uri, text.IndexOf("float target", StringComparison.Ordinal) + 6, 6),
                (uri, text.LastIndexOf("target()", StringComparison.Ordinal), 6));
            Assert.Empty(index.RejectionDetails.Items);
        }
        [Fact]
        public void DependencyClosureDoesNotUseSingleSourceCharacterLimit()
        {
            Write("one.hlsl", "/*" + new string('x', 20000) + "*/\nfloat helper(){return 1;}\n");
            Write("two.hlsl", "/*" + new string('y', 20000) + "*/\n");
            string text = Program("#include \"one.hlsl\"\n#include \"two.hlsl\"\nfloat target(){return helper();}\nfloat use(){return target();}");
            string path = Write("closure.shader", text), uri = UriFor(path);
            using var index = Discover();
            Exact(index.Query(uri, text.IndexOf("target", StringComparison.Ordinal), true, default),
                (uri, text.IndexOf("target", StringComparison.Ordinal), 6),
                (uri, text.LastIndexOf("target", StringComparison.Ordinal), 6));
            Assert.DoesNotContain(index.RejectionDetails.Items, d => d.Reason.Contains("Dependency total UTF-16", StringComparison.Ordinal));
        }
        [Fact]
        public void SharedIncludeTwoConsumersKeepStrictOriginalLocations()
        {
            Write("types.hlsl", "#ifndef TYPES_INCLUDED\n#define TYPES_INCLUDED\nfloat scale;\n#endif\n");
            Write("common.hlsl", "#include \"types.hlsl\"\nfloat helper(){return scale;}");
            string text = "Shader \"X\" { SubShader { HLSLINCLUDE\n#include \"common.hlsl\"\nfloat shared(){return helper();}\nENDHLSL\n" +
                "Pass { HLSLPROGRAM\nfloat a(){return shared();}\nENDHLSL\n} " +
                "Pass { HLSLPROGRAM\nfloat b(){return shared();}\nENDHLSL\n} } }";
            string path = Write("shared.shader", text), uri = UriFor(path);
            using var index = Discover();
            Exact(index.Query(uri, text.IndexOf("shared", StringComparison.Ordinal), true, default),
                (uri, text.IndexOf("shared", StringComparison.Ordinal), 6),
                (uri, text.IndexOf("return shared", StringComparison.Ordinal) + 7, 6),
                (uri, text.LastIndexOf("return shared", StringComparison.Ordinal) + 7, 6));
        }
        [Fact]
        public void ConditionalHeaderFallbackRemainsExactAcrossRepeatedQueries()
        {
            string text = "#if defined(ENABLED)\nfloat f(){return 1;}\n#endif";
            string header = Write("conditional.hlsl", text), uri = UriFor(header);
            string body = "#define ENABLED 1\n#include \"conditional.hlsl\"\nfloat g(){return f();}";
            string consumer = Write("consumer.hlsl", body);
            using var index = Discover();
            for (int i = 0; i < 10; i++)
            {
                Exact(index.Query(uri, text.IndexOf("float f", StringComparison.Ordinal) + 6, true, default),
                    (uri, text.IndexOf("float f", StringComparison.Ordinal) + 6, 1),
                    (UriFor(consumer), body.IndexOf("return f", StringComparison.Ordinal) + 7, 1));
            }
            Assert.Equal(2, index.Builds);
            Console.WriteLine($"conditional aggregation samples=10 builds={index.Builds} hits={index.Hits} exactSites=2");
        }
        [Fact]
        public void EvictedResponseContextRetainsExternalMacroDependency()
        {
            string external = Path.Combine(Path.GetTempPath(), "external-dependency-" + Guid.NewGuid() + ".hlsl");
            try
            {
                File.WriteAllText(external, "float externalValue(){return 1;}");
                string header = Write("shared.hlsl", "float f(){return 1;}"), uri = UriFor(header);
                for (int i = 0; i < 12; i++)
                {
                    string extra = i == 0 ? "#define EXTERNAL \"" + Path.GetFileName(external) + "\"\n#include EXTERNAL\n" : "";
                    Write(i.ToString("D2") + ".hlsl", extra + "#include \"shared.hlsl\"\nfloat g(){return f();}");
                }
                using var index = Discover(new IncludeConfiguration(root, new[] { Path.GetDirectoryName(external)! })); index.MaximumQueryBuilds = 32;
                var first = index.Query(uri, 6, true, default);
                Assert.Equal(13, first.References.Count);
                Assert.Equal(13, index.Builds); Assert.Equal(8, index.CacheCount); Assert.True(index.Evictions >= 5);
                var second = index.Query(uri, 6, true, default);
                Assert.Equal(13, second.References.Count);
                var expected = Enumerable.Range(0, 12).Select(i =>
                {
                    string path = Path.Combine(root, i.ToString("D2") + ".hlsl");
                    return (UriFor(path), File.ReadAllText(path).IndexOf("return f", StringComparison.Ordinal) + 7, 1);
                }).Prepend((uri, 6, 1)).ToArray();
                int builds = index.Builds;
                for (int sample = 0; sample < 30; sample++) { Exact(index.Query(uri, 6, true, default), expected); }
                Assert.Equal(builds, index.Builds);
                Console.WriteLine($"stable aggregation samples=30 exactSites=13 newBuilds={index.Builds - builds} retainedContexts={index.CacheCount}");
                // The second query has cleared the transient response contexts.
                File.WriteAllText(external, "float externalValue(){return 2;}");
                Assert.False(index.IsCurrent(default));
                Assert.Equal(ReferenceQueryState.Stale, index.Query(uri, 6, true, default).State);
            }
            finally { File.Delete(external); }
        }
        [Fact]
        public void PassIsolationAndSharedOwnersUseOriginalCoordinates()
        {
            string text = "Shader \"X\" { SubShader { HLSLINCLUDE\nfloat shared(){return 1;}\nENDHLSL\n" +
                "Pass { HLSLPROGRAM\nfloat f(){return shared();} float a(){return f();}\nENDHLSL\n} " +
                "Pass { HLSLPROGRAM\nfloat f(){return shared();} float b(){return f();}\nENDHLSL\n} } }";
            string path = Write("passes.shader", text), uri = UriFor(path);
            using var index = Discover();
            int first = text.IndexOf("float f", StringComparison.Ordinal) + 6;
            Exact(index.Query(uri, first, true, default), (uri, first, 1), (uri, text.IndexOf("return f", StringComparison.Ordinal) + 7, 1));
            Assert.Equal(1, index.Builds);
            int shared = text.IndexOf("shared", StringComparison.Ordinal);
            Exact(index.Query(uri, shared, true, default), (uri, shared, 6),
                (uri, text.IndexOf("return shared", StringComparison.Ordinal) + 7, 6),
                (uri, text.LastIndexOf("return shared", StringComparison.Ordinal) + 7, 6));
            Assert.Equal(3, index.Builds); // Different spelling invalidates specialized contexts.
        }
        [Fact]
        public void RefreshPreservesUnrelatedContextsAndRebuildsAffectedDependencies()
        {
            string h = Write("shared.hlsl", "float f(){return 1;}"), uri = UriFor(h);
            string body = Program("#include \"shared.hlsl\"\nfloat g(){return f();}");
            string main = Write("main.shader", body);
            string unrelated = Write("unrelated.hlsl", "float other(){return 0;}");
            using var index = Discover();
            Exact(index.Query(uri, 6, true, default), (uri, 6, 1), (UriFor(main), body.IndexOf("return f", StringComparison.Ordinal) + 7, 1));
            int builds = index.Builds;
            File.WriteAllText(unrelated, "float other(){return 2;}");
            index.Refresh(default); while (index.Step(default)) { }
            Exact(index.Query(uri, 6, true, default), (uri, 6, 1), (UriFor(main), body.IndexOf("return f", StringComparison.Ordinal) + 7, 1));
            Assert.Equal(builds, index.Builds);
            for (int sample = 0; sample < 30; sample++)
            {
                File.WriteAllText(unrelated, "float other(){return " + sample + ";}");
                index.Refresh(default); while (index.Step(default)) { }
                Exact(index.Query(uri, 6, true, default), (uri, 6, 1), (UriFor(main), body.IndexOf("return f", StringComparison.Ordinal) + 7, 1));
                Assert.Equal(builds, index.Builds);
            }
            Console.WriteLine($"unaffected Program reuse samples=30 newBuilds={index.Builds - builds} cacheHits={index.Hits}");
            File.WriteAllText(h, "float f(){return 3;}");
            index.Refresh(default); while (index.Step(default)) { }
            Exact(index.Query(uri, 6, true, default), (uri, 6, 1), (UriFor(main), body.IndexOf("return f", StringComparison.Ordinal) + 7, 1));
            Assert.Equal(builds + 2, index.Builds);
        }
        [Fact]
        public void RenameDeleteAndOverlayCloseRefreshExactSets()
        {
            string header = Write("shared.hlsl", "float f(){return 1;}");
            string body = Program("#include \"shared.hlsl\"\nfloat g(){return f();}");
            string main = Write("main.shader", body), uri = UriFor(main);
            using var index = Discover();
            Exact(index.Query(UriFor(header), 6, false, default), (uri, body.IndexOf("return f", StringComparison.Ordinal) + 7, 1));
            string overlay = body.Replace("return f();", "return f()+f();", StringComparison.Ordinal);
            documents.Open(uri, "shaderlab", overlay, 1);
            index.Refresh(default); while (index.Step(default)) { }
            Exact(index.Query(UriFor(header), 6, false, default), (uri, overlay.IndexOf("return f", StringComparison.Ordinal) + 7, 1), (uri, overlay.LastIndexOf("f()", StringComparison.Ordinal), 1));
            documents.Close(uri);
            index.Refresh(default); while (index.Step(default)) { }
            Exact(index.Query(UriFor(header), 6, false, default), (uri, body.IndexOf("return f", StringComparison.Ordinal) + 7, 1));
            string renamed = Path.Combine(root, "renamed.shader"); File.Move(main, renamed);
            index.Refresh(default); while (index.Step(default)) { }
            Exact(index.Query(UriFor(header), 6, false, default), (UriFor(renamed), body.IndexOf("return f", StringComparison.Ordinal) + 7, 1));
            File.Delete(renamed);
            index.Refresh(default); while (index.Step(default)) { }
            Exact(index.Query(UriFor(header), 6, false, default));
        }
        [Fact]
        public void MissedEventRecoversAfterStaleBarrier()
        {
            string header = Write("shared.hlsl", "float f(){return 1;}");
            using var index = Discover();
            Exact(index.Query(UriFor(header), 6, true, default), (UriFor(header), 6, 1));
            string body = Program("#include \"shared.hlsl\"\nfloat g(){return f();}");
            string main = Write("new.shader", body);
            Assert.Equal(ReferenceQueryState.Stale, index.Query(UriFor(header), 6, true, default).State);
            Exact(index.Query(UriFor(header), 6, true, default), (UriFor(header), 6, 1), (UriFor(main), body.IndexOf("return f", StringComparison.Ordinal) + 7, 1));
        }
        [Theory]
        [InlineData(50, false)]
        [InlineData(200, false)]
        [InlineData(700, false)]
        public void LongConsumerBudgetIsDiagnosedNotCertifiedAbsent(int declarations, bool limited)
        {
            string header = Write("shared.hlsl", "float f(){return 1;}");
            string body = Program("#include \"shared.hlsl\"\n" + string.Concat(Enumerable.Range(0, declarations).Select(i => "float v" + i + ";\n")) + "float g(){return f();}");
            string main = Write("main.shader", body);
            using var index = Discover();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var result = index.Query(UriFor(header), 6, true, default);
            clock.Stop();
            Assert.Equal(ReferenceQueryState.Partial, result.State);
            Assert.Equal(limited, result.Gaps.HasFlag(IndexCoverageGap.BudgetExceeded));
            if (!limited) { Exact(result, (UriFor(header), 6, 1), (UriFor(main), body.IndexOf("return f", StringComparison.Ordinal) + 7, 1)); }
            else { Exact(result, (UriFor(header), 6, 1)); }
            Console.WriteLine($"long-consumer declarations={declarations} queryMs={clock.Elapsed.TotalMilliseconds:F3} contextMaxMs={index.Timings["contextBuildMaxMs"]:F3} gaps={result.Gaps}");
        }
        [Fact]
        public void TokenOverflowRetainsUnknownAndUnaffectedExactReferences()
        {
            string header = Write("shared.hlsl", "float f(){return 1;}");
            Write("dense.hlsl", string.Concat(Enumerable.Repeat("float a;", 3000)));
            using var index = Discover();
            Exact(index.Query(UriFor(header), 6, true, default), (UriFor(header), 6, 1));
            Assert.True(index.Gaps.HasFlag(IndexCoverageGap.BudgetExceeded));
            Assert.Equal(2, index.Builds);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TerminalInventoryFailureIsPartialAndDisposedIsStale(bool budget)
        {
            if (budget) { Write("large.hlsl", new string(' ', 16 * 1024 * 1024 + 1)); }
            else { Directory.Delete(root); }
            using var index = new OnDemandReferenceIndex(new WorkspaceFileProvider(documents), Configuration(), new IncludeConfiguration(root));
            while (index.Step(default)) { }
            Assert.False(index.Completed);
            Assert.NotNull(index.DiscoveryFailureReason);
            var result = index.Query(UriFor(Path.Combine(root, "main.hlsl")), 0, true, default);
            Assert.Equal(ReferenceQueryState.Partial, result.State);
            Assert.Empty(result.References);
            Assert.True(result.Gaps.HasFlag(IndexCoverageGap.DiscoveryIncomplete));
            Assert.True(result.Gaps.HasFlag(budget ? IndexCoverageGap.BudgetExceeded : IndexCoverageGap.UnknownDependency));
            Assert.True(index.CanCommitDiscoveryFailure(result, default));
            Assert.False(index.Step(default));
            index.Dispose();
            Assert.False(index.CanCommitDiscoveryFailure(result, default));
            Assert.Equal(ReferenceQueryState.Stale, index.Query("file:///main.hlsl", 0, true, default).State);
            if (!budget) { Directory.CreateDirectory(root); }
        }
        [Fact]
        public void BoundedQueriesRotateConsumersAndCancellationNeverPublishesInterruptedContext()
        {
            string header = Write("shared.hlsl", "float f(){return 1;}");
            var consumers = Enumerable.Range(0, 12).Select(i => Write(i.ToString("D2") + ".hlsl",
                "#include \"shared.hlsl\"\nfloat g(){return f();}" )).ToArray();
            using var index = Discover();
            index.MaximumQueryBuilds = 2;
            var seen = new System.Collections.Generic.HashSet<string>();
            for (int i = 0; i < 16; i++)
            {
                int before = index.Builds;
                var result = index.Query(UriFor(header), 6, true, default);
                Assert.InRange(index.Builds - before, 0, 2);
                Assert.Equal(ReferenceQueryState.Partial, result.State);
                Assert.All(seen, uri => Assert.Contains(result.References, r => r.Uri == uri));
                seen.UnionWith(result.References.Select(r => r.Uri));
                Assert.InRange(index.CacheCount, 0, 8);
            }
            Assert.All(consumers, p => Assert.Contains(UriFor(p), seen));
            var expected = consumers.Select(p => (UriFor(p), File.ReadAllText(p).IndexOf("return f", StringComparison.Ordinal) + 7, 1))
                .Prepend((UriFor(header), 6, 1)).ToArray();
            Exact(index.Query(UriFor(header), 6, true, default), expected);
            using var cancellation = new CancellationTokenSource();
            index.BeforeContextBuild = () => cancellation.Cancel();
            int builds = index.Builds;
            Assert.Throws<OperationCanceledException>(() => index.Query(UriFor(consumers[0]), 6, true, cancellation.Token));
            Assert.Equal(builds, index.Builds);
        }
        [Fact]
        public void SharedHeaderReverseTransitiveCycleAndNameCandidatesProduceOnlyBoundExactSites()
        {
            string header = Write("shared.hlsl", "float f(){return 1;}");
            Write("middle.hlsl", "#include \"shared.hlsl\"\n");
            string aText = Program("#include \"middle.hlsl\"\nfloat a(){return f();}");
            string bText = Program("#include \"shared.hlsl\"\nfloat b(){return f();}");
            string a = Write("a.shader", aText), b = Write("b.shader", bText);
            Write("unrelated.shader", Program("float f(){return 2;} float c(){return f();}"));
            // A disconnected cycle must not cause traversal to loop or force analysis.
            Write("cycleA.hlsl", "#include \"cycleB.hlsl\"\n"); Write("cycleB.hlsl", "#include \"cycleA.hlsl\"\n");
            using var index = Discover();
            Exact(index.Query(UriFor(header), 6, true, default), (UriFor(header), 6, 1),
                (UriFor(a), aText.IndexOf("return f", StringComparison.Ordinal) + 7, 1),
                (UriFor(b), bText.IndexOf("return f", StringComparison.Ordinal) + 7, 1));
            Assert.Equal(3, index.Builds); // Header and name-bearing consumers, not empty middle/unrelated/cycle.
            int builds = index.Builds;
            Exact(index.Query(UriFor(a), aText.IndexOf("return f", StringComparison.Ordinal) + 7, false, default),
                (UriFor(a), aText.IndexOf("return f", StringComparison.Ordinal) + 7, 1),
                (UriFor(b), bText.IndexOf("return f", StringComparison.Ordinal) + 7, 1));
            Assert.Equal(builds, index.Builds); Assert.True(index.Hits >= 3);
        }
        [Fact]
        public void MacroIncludeAndTokenPasteAreUnknownNotNegativeNameEvidence()
        {
            string header = Write("shared.hlsl", "float f(){return 1;}");
            Write("macro.shader", Program("#define HEADER \"shared.hlsl\"\n#include HEADER\n#define JOIN(a,b) a ## b\nfloat g(){return JOIN(f,)();}"));
            using var index = Discover();
            var result = index.Query(UriFor(header), 6, true, default);
            Assert.Equal(ReferenceQueryState.Partial, result.State);
            Assert.True(result.Gaps.HasFlag(IndexCoverageGap.Unsupported));
            Assert.Equal(2, index.Builds); // Unknown consumer is analyzed even without plain f token.
            Assert.All(result.References, r => Assert.Equal(UriFor(header), r.Uri));
        }
        [Fact]
        public void FormerlyMissingIncludeCreationInvalidatesDiscoveryAndRebuildFindsConsumer()
        {
            string header = Write("shared.hlsl", "float f(){return 1;}");
            string body = Program("#include \"missing.hlsl\"\nfloat g(){return f();}");
            string consumer = Write("main.shader", body);
            using var index = Discover();
            Assert.Equal(ReferenceQueryState.Partial, index.Query(UriFor(header), 6, true, default).State);
            Write("missing.hlsl", "#include \"shared.hlsl\"\n");
            Assert.False(index.IsCurrent(default));
            Assert.Equal(ReferenceQueryState.Stale, index.Query(UriFor(header), 6, true, default).State);
            using var rebuilt = Discover();
            Exact(rebuilt.Query(UriFor(header), 6, true, default), (UriFor(header), 6, 1),
                (UriFor(consumer), body.IndexOf("return f", StringComparison.Ordinal) + 7, 1));
        }
        [Fact]
        public void OverlayEditCloseAndNewConsumerVetoOldResponseAndRebuildUsesDisk()
        {
            string header = Write("shared.hlsl", "float f(){return 1;}");
            string disk = Program("#include \"shared.hlsl\"\nfloat g(){return f();}");
            string path = Write("main.shader", disk), uri = UriFor(path);
            string overlay = Program("#include \"shared.hlsl\"\nfloat g(){return f()+f();}");
            documents.Open(uri, "shaderlab", overlay, 1);
            using var index = Discover();
            Exact(index.Query(UriFor(header), 6, false, default),
                (uri, overlay.IndexOf("return f", StringComparison.Ordinal) + 7, 1), (uri, overlay.LastIndexOf("f()", StringComparison.Ordinal), 1));
            documents.Close(uri);
            Assert.False(index.IsCurrent(default));
            using var rebuilt = Discover();
            Exact(rebuilt.Query(UriFor(header), 6, false, default), (uri, disk.IndexOf("return f", StringComparison.Ordinal) + 7, 1));
            Write("new.shader", disk);
            Assert.False(rebuilt.IsCurrent(default));
        }
        [Fact]
        public void IncludeConfigurationIsolatedAndDependencyMutationVetoesCommit()
        {
            string first = Path.Combine(root, "first"), second = Path.Combine(root, "second");
            Directory.CreateDirectory(first); Directory.CreateDirectory(second);
            string h1 = Write("first/shared.hlsl", "float f(){return 1;}"), h2 = Write("second/shared.hlsl", "float f(){return 2;}");
            string body = Program("#include <shared.hlsl>\nfloat g(){return f();}");
            string main = Write("main.shader", body);
            using var one = Discover(new IncludeConfiguration(root, new[] { first }));
            Exact(one.Query(UriFor(h1), 6, false, default), (UriFor(main), body.IndexOf("return f", StringComparison.Ordinal) + 7, 1));
            using var two = Discover(new IncludeConfiguration(root, new[] { second }));
            Exact(two.Query(UriFor(h2), 6, false, default), (UriFor(main), body.IndexOf("return f", StringComparison.Ordinal) + 7, 1));
            Assert.Empty(two.Query(UriFor(h1), 6, false, default).References);
            File.WriteAllText(h2, "float f(){return 3;}");
            Assert.False(two.IsCurrent(default));
        }
        [Fact]
        public void CacheEvictsAtEightAndCancellationPropagates()
        {
            var files = Enumerable.Range(0, 12).Select(i => Write(i + ".hlsl", "float f(){return 1;}" )).ToArray();
            using var index = Discover();
            foreach (string file in files) { Exact(index.Query(UriFor(file), 6, true, default), (UriFor(file), 6, 1)); }
            Assert.Equal(8, index.CacheCount); Assert.Equal(4, index.Evictions);
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => index.Query(UriFor(files[0]), 6, true, cancellation.Token));
            Assert.Equal(8, index.CacheCount);
        }
        [Fact]
        public void CommentsStringsContinuationAndOverloadNeverBecomeReferenceProof()
        {
            string text = "float f(float x){return x;} float f(float x,float y){return y;} float g(){return f(1,2);}";
            string header = Write("shared.hlsl", text);
            Write("comments.hlsl", "// #include \"shared.hlsl\"\n// f\nstatic const int unrelated=1;");
            Write("continuation.hlsl", "#include \\\n \"shared.hlsl\"\nfloat g(){return f(1,2);}");
            using var index = Discover();
            var result = index.Query(UriFor(header), 6, true, default);
            Exact(result, (UriFor(header), 6, 1));
            Assert.True(result.Gaps.HasFlag(IndexCoverageGap.Unsupported));
            Assert.Equal(2, index.Builds); // comment-only spelling does not manufacture an edge.
        }
        [Fact]
        public void LegacyFacadeOptInRunsDiscoveryOnlyAndUsesProductionQuery()
        {
            string path = Write("test.hlsl", "float f(){return 1;}");
            using var index = new WorkspaceReferenceIndex(new WorkspaceFileProvider(documents), Configuration(), new IncludeConfiguration(root));
            while (index.Step(default)) { }
            Assert.True(index.Completed); Assert.True(index.Timings.ContainsKey("discoveryMs"));
            Exact(index.Query(UriFor(path), 6, true, default), (UriFor(path), 6, 1));
            Assert.Equal(1, index.Rejections["semanticBuilds"]);
        }
    }
}
