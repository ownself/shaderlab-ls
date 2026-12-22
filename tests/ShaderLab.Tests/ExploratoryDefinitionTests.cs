using System;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class ExploratoryDefinitionTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "exploratory-definition-" + Guid.NewGuid().ToString("N"));
        private readonly DocumentStore documents = new();
        public ExploratoryDefinitionTests() { Directory.CreateDirectory(root); }
        private DocumentAnalysis Host(string text, string language = "hlsl")
        {
            string uri = new Uri(Path.Combine(root, language == "hlsl" ? "host.hlsl" : "host.shader")).AbsoluteUri;
            if (documents.Get(uri) != null) { documents.Close(uri); } documents.Open(uri, language, text, 1); return new DocumentAnalysis(documents.Get(uri)!);
        }
        private ExploratoryDefinitionResult Query(DocumentAnalysis host, string spelling = "target", CancellationToken token = default)
            => ExploratoryDefinition.Query(host, host.Source.Text.LastIndexOf(spelling, StringComparison.Ordinal), new WorkspaceFileProvider(documents), new IncludeConfiguration(root), token);
        [Fact]
        public void PhysicalHeadersOverloadsUtf16AndStrictFailureRemainSeparate()
        {
            File.WriteAllText(Path.Combine(root, "functions.hlsl"), "// 😀 UTF16\nfloat target(float x);\nfloat2 target(float2 x){return x;}\n");
            var host = Host("#error unsupported entry\n#include \"functions.hlsl\"\nfloat use(){return target(1);}");
            var capture = EntryDependencies.Capture(host, new WorkspaceFileProvider(documents), new IncludeConfiguration(root), CancellationToken.None);
            var strict = host.RoutedEntries.Single(); var before = strict.Analysis.Status;
            var result = Query(host);
            Assert.Equal("Exploratory", result.Status.Mode); Assert.Equal("Partial", result.Status.Coverage);
            Assert.Equal(2, result.Locations.Count); Assert.Equal(before, strict.Analysis.Status);
            Assert.All(result.Status.Candidates, c => { Assert.Equal(6, c.Location.Range.Start.Character + (c.Location.Range.Start.Line == 2 ? -1 : 0)); Assert.Contains("target(", c.Signature); });
            Assert.Single(result.Status.Edges); Assert.True(result.Reads.IsCurrent());
            Assert.Null(host.Guarded); Assert.Empty(host.Composed);
        }
        [Theory]
        [InlineData("float target();\nfloat use(){return obj.target();}")]
        [InlineData("float target();\n// target()")]
        [InlineData("float target();\n\"target()\"")]
        [InlineData("float target();\n#define CALL target()")]
        [InlineData("float target();\nfloat use(){return target;}")]
        public void OnlyDirectWrittenCallIdentifiersAreSupported(string text)
        { Assert.Empty(Query(Host(text)).Locations); }
        [Fact]
        public void MacroGeneratedAndConditionalPieceHeadersAreWithheld()
        {
            var host = Host("#define DECL float target();\nDECL\nfloat\n#if A\ntarget\n#else\nother\n#endif\n();\nfloat use(){return target();}");
            Assert.Empty(Query(host).Locations);
        }
        [Fact]
        public void ActualProgramAndSharedSegmentsExcludeSiblingPrograms()
        {
            var host = Host("Shader \"x\" { SubShader { HLSLINCLUDE\nfloat target();\nENDHLSL\nPass { HLSLPROGRAM\nfloat use(){return target();}\nENDHLSL } Pass { HLSLPROGRAM\nfloat target(int x);\nENDHLSL } } }", "shaderlab");
            var result = ExploratoryDefinition.Query(host, host.Source.Text.IndexOf("return target", StringComparison.Ordinal) + 7, new WorkspaceFileProvider(documents), new IncludeConfiguration(root));
            Assert.Single(result.Locations); Assert.Equal(2, result.Status.Sources.Count);
        }
        [Fact]
        public void WrittenInactiveIncludesCyclesAndDiamondUseSharedProvenanceNodes()
        {
            File.WriteAllText(Path.Combine(root, "a.hlsl"), "#include \"leaf.hlsl\"\n");
            File.WriteAllText(Path.Combine(root, "b.hlsl"), "#include \"leaf.hlsl\"\n");
            File.WriteAllText(Path.Combine(root, "leaf.hlsl"), "#include \"a.hlsl\"\nfloat target();\n");
            var host = Host("#if 0\n#include \"a.hlsl\"\n#endif\n#include \"b.hlsl\"\n#include COMPUTED\n#include \"missing.hlsl\"\nfloat use(){return target();}");
            var result = Query(host);
            Assert.Single(result.Locations); Assert.Equal(4, result.Status.Sources.Count); Assert.Equal(7, result.Status.Edges.Count);
            Assert.Contains(result.Status.Gaps, g => g.Kind == "ComputedInclude"); Assert.Contains(result.Status.Gaps, g => g.Kind == "Unavailable");
            Assert.NotEmpty(result.Status.Edges[0].BranchPath);
        }
        [Theory]
        [InlineData(1, 100000, 256, 32, 128)]
        [InlineData(100000, 3, 256, 32, 128)]
        [InlineData(100000, 100000, 1, 32, 128)]
        [InlineData(100000, 100000, 256, 0, 128)]
        [InlineData(100000, 100000, 256, 32, 1)]
        public void IndependentLimitsDiscardAllStagedCandidates(int tokens, int work, int edges, int depth, int candidates)
        {
            File.WriteAllText(Path.Combine(root, "header.hlsl"), "float target(int x);\n#include \"absent.hlsl\"\n");
            var host = Host("float target();\n#include \"header.hlsl\"\nfloat use(){return target();}");
            var result = ExploratoryDefinition.QueryCore(host, host.Source.Text.LastIndexOf("target", StringComparison.Ordinal), new WorkspaceFileProvider(documents), new IncludeConfiguration(root), CancellationToken.None, tokens, work, edges, depth, candidates);
            Assert.Equal("ResourceLimit", result.Status.Outcome); Assert.Empty(result.Locations); Assert.Equal(0, result.Status.CandidateCount);
        }
        [Fact]
        public void CancellationDoesNotPoisonRetryAndFullReadSetDetectsMissingCreationAndContentEdits()
        {
            string header = Path.Combine(root, "header.hlsl");
            File.WriteAllText(header, "float target();");
            var host = Host("#include \"header.hlsl\"\n#include \"missing.hlsl\"\nfloat use(){return target();}");
            using var cancel = new CancellationTokenSource(); cancel.Cancel(); Assert.Throws<OperationCanceledException>(() => Query(host, token: cancel.Token));
            var result = Query(host); Assert.Single(result.Locations); Assert.True(result.Reads.IsCurrent());
            var stamp = File.GetLastWriteTimeUtc(header); File.WriteAllText(header, "float edited();"); File.SetLastWriteTimeUtc(header, stamp);
            Assert.False(result.Reads.IsCurrent());
            result = Query(host); Assert.Empty(result.Locations); File.WriteAllText(Path.Combine(root, "missing.hlsl"), "float target();");
            Assert.False(result.Reads.IsCurrent()); Assert.Single(Query(host).Locations);
        }
        [Fact]
        public void IncludedConditionalDepthLimitDiscardsPriorPhysicalCandidate()
        {
            string deep = string.Concat(Enumerable.Repeat("#if A\n", 65)) + "float target(int x);\n" + string.Concat(Enumerable.Repeat("#endif\n", 65));
            File.WriteAllText(Path.Combine(root, "deep.hlsl"), deep);
            var host = Host("Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n#error failed\nfloat target();\n#include \"deep.hlsl\"\nfloat use(){return target();}\nENDHLSL\n} } }", "shaderlab");
            var result = Query(host);
            Assert.Equal("ResourceLimit", result.Status.Outcome); Assert.Empty(result.Locations);
            Assert.Empty(result.Status.Candidates); Assert.Equal(0, result.Status.CandidateCount);
            Assert.Equal(2, result.Status.Sources[0].Functions); // target and use parsed before included source fails.
            Assert.Contains(result.Status.Gaps, g => g.Kind == "ResourceLimit" && g.Reason.Contains("64", StringComparison.Ordinal));
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => Query(host, token: cancellation.Token));
        }
        [Fact]
        public void MacroFunctionCoexistenceDoesNotRelaxFunctionOwnerChecks()
        {
            var coexist = Query(Host("float target();\n#define target(x) replacement(x)\nfloat use(){return target(1);}"));
            Assert.Equal(new[] { "Function", "Macro" }, coexist.Status.Candidates.Select(c => c.Kind));
            Assert.Empty(Query(Host("{\nfloat target();\n}\nfloat use(){return target();}")).Locations);
            Assert.Empty(Query(Host("float target(\n#if P\nfloat x\n#endif\n);\nfloat use(){return target();}")).Locations);
        }
        [Fact]
        public void PackageMetadataContentChangeInvalidatesEvenWithSameTimestamp()
        {
            string package = Path.Combine(root, "Packages", "example"); Directory.CreateDirectory(package);
            string metadata = Path.Combine(package, "package.json"); File.WriteAllText(metadata, "{\"name\":\"example\"}");
            File.WriteAllText(Path.Combine(package, "functions.hlsl"), "float target();");
            var host = Host("#include \"Packages/example/functions.hlsl\"\nfloat use(){return target();}");
            var result = Query(host); Assert.Single(result.Locations);
            var stamp = File.GetLastWriteTimeUtc(metadata); File.WriteAllText(metadata, "{\"name\":\"changed\"}"); File.SetLastWriteTimeUtc(metadata, stamp);
            Assert.False(result.Reads.IsCurrent()); Assert.Empty(Query(host).Locations);
        }
        [Fact]
        public void HeaderOverlayCloseReopenInvalidatesReadSet()
        {
            string path = Path.Combine(root, "header.hlsl"), uri = new Uri(path).AbsoluteUri;
            File.WriteAllText(path, "float other();"); documents.Open(uri, "hlsl", "float target();", 1);
            var host = Host("#include \"header.hlsl\"\nfloat use(){return target();}");
            var result = Query(host); Assert.Single(result.Locations);
            documents.Close(uri); documents.Open(uri, "hlsl", "float target();", 1);
            Assert.False(result.Reads.IsCurrent()); Assert.Single(Query(host).Locations);
            documents.Close(uri); Assert.Empty(Query(host).Locations);
        }
        [Theory]
        [InlineData("struct target { float value; };\ntarget use;", "Type")]
        [InlineData("typedef float target;\ntarget use;", "Type")]
        [InlineData("#define target\nfloat use(){ target(); }", "Macro")]
        [InlineData("#define target Other\nfloat use(){ target(); }", "Macro")]
        [InlineData("#define target(x) x\ntarget(frag, Output IN) {}", "Macro")]
        public void PhysicalMacroAndTypeKindsHaveExactOriginalSpans(string text, string kind)
        {
            var result = Query(Host(text)); var candidate = Assert.Single(result.Status.Candidates);
            Assert.Equal(kind, candidate.Kind);
            Assert.Equal(6, candidate.Location.Range.End.Character - candidate.Location.Range.Start.Character);
            Assert.Contains("not actual expanded-use bindings", result.Status.Interpretation);
        }
        [Theory]
        [InlineData("struct Owner { struct target { float x; }; };\ntarget use;")]
        [InlineData("#define target(a,) a\nfloat use(){target();}")]
        [InlineData("#define target(a,a) a\nfloat use(){target();}")]
        [InlineData("#define target(a a\nfloat use(){target();}")]
        [InlineData("struct target {float x;};\nfloat use(){return obj.target();}")]
        [InlineData("struct target {float x;};\n// target value")]
        public void PhysicalCandidatesRejectMalformedAndNonOwnedContexts(string text)
        { Assert.Empty(Query(Host(text)).Locations); }
        [Fact]
        public void MacroHistoryAlternativesAndUtf16ProvenanceRemainPotential()
        {
            File.WriteAllText(Path.Combine(root, "header.hlsl"), "/*😀*/ #define target(x) x\n#undef target\n#if A\n#define target\n#else\n#define target Other\n#endif\n");
            var result = Query(Host("#include \"header.hlsl\"\nfloat use(){target();}"));
            Assert.Equal(3, result.Status.Candidates.Count); Assert.Equal(15, result.Status.Candidates[0].Location.Range.Start.Character);
            Assert.All(result.Status.Candidates, c => Assert.Equal("Macro", c.Kind));
            Assert.NotEmpty(result.Status.Candidates[1].BranchPath); Assert.Single(result.Status.Edges); Assert.True(result.Reads.IsCurrent());
        }
        [Theory]
        [InlineData("#define target(x) x\n#define target\nfloat use(){target();}")]
        [InlineData("struct target {float x;};\ntypedef float target;\ntarget value;")]
        public void NewCandidateKindsRespectAtomicCandidateLimitAndCancellation(string text)
        {
            var host = Host(text);
            var result = ExploratoryDefinition.QueryCore(host, text.LastIndexOf("target", StringComparison.Ordinal), new WorkspaceFileProvider(documents), new IncludeConfiguration(root), CancellationToken.None, 100000, 100000, 256, 32, 1);
            Assert.Equal("ResourceLimit", result.Status.Outcome); Assert.Empty(result.Locations); Assert.Empty(result.Status.Candidates);
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            Assert.Throws<OperationCanceledException>(() => Query(host, token: cancel.Token));
            Assert.Equal(2, Query(host).Status.Candidates.Count);
        }
        [Fact]
        public void GeneratedHeaderTypeArgumentAndConditionalStructOwnerArePhysicalOnly()
        {
            Assert.Single(Query(Host("struct target {float x;};\nDECLARE(frag,target IN) {}" )).Locations);
            Assert.Empty(Query(Host("struct target\n#if A\n{float x;};\n#endif\ntarget value;")).Locations);
            Assert.Empty(Query(Host("#define DECL struct target {float x;};\nDECL\ntarget value;")).Locations);
        }
        [Theory]
        [InlineData(".")] [InlineData("->")] [InlineData("::")]
        public void DirectiveInterruptedMemberSpellingCannotDiscoverGlobalDeclaration(string access)
        {
            var result = Query(Host("float target();\nfloat use(){return obj" + access + "\n#if A\ntarget();\n#endif\n}"));
            Assert.Empty(result.Locations);
            Assert.Contains(result.Status.Gaps, g => g.Kind == "UnsupportedQuery");
        }
        [Theory]
        [InlineData("prior();\n#if A\ntarget();\n#endif")]
        [InlineData("#if A\nprior();\n#else\nprior();\n#endif\ntarget();")]
        [InlineData("if (ready) {}\n#if A\ntarget();\n#endif")]
        public void DirectiveInterruptedStatementBoundaryAllowsPhysicalMacroCall(string statements)
        {
            var result = Query(Host("#define target()\nfloat use(){\n" + statements + "\n}"));
            Assert.Equal("Macro", Assert.Single(result.Status.Candidates).Kind);
        }
        [Theory]
        [InlineData(".")] [InlineData("->")] [InlineData("::")]
        public void DirectiveInterruptedAlternativeReceiverStillRejectsGlobalDeclaration(string access)
        {
            var result = Query(Host("float target();\nfloat use(){\n#if A\nobj" + access + "\n#endif\ntarget();\n}"));
            Assert.Empty(result.Locations);
            Assert.Contains(result.Status.Gaps, g => g.Kind == "UnsupportedQuery");
        }
        [Fact]
        public void ContinuedMacroRetainsExactPhysicalNameHeaderAndSignature()
        {
            const string definition = "#define target(x) \\\n  replace(x, \"quoted\\\\path\")";
            var host = Host(definition + "\nfloat use(){target();}");
            var candidate = Assert.Single(Query(host).Status.Candidates);
            Assert.Equal("Macro", candidate.Kind);
            Assert.Equal(host.Document.Uri, candidate.Location.Uri);
            Assert.Equal(0, candidate.Location.Range.Start.Line); Assert.Equal(8, candidate.Location.Range.Start.Character);
            Assert.Equal(0, candidate.Location.Range.End.Line); Assert.Equal(14, candidate.Location.Range.End.Character);
            Assert.Equal(0, candidate.Header.Start.Line); Assert.Equal(0, candidate.Header.Start.Character);
            Assert.Equal(1, candidate.Header.End.Line); Assert.Equal(28, candidate.Header.End.Character);
            Assert.Equal(definition, candidate.Signature);
        }
        [Theory]
        [InlineData("#if target", "Macro")]
        [InlineData("#if defined(target)", "Macro")]
        [InlineData("#ifdef target", "Macro")]
        [InlineData("#ifndef target", "Macro")]
        [InlineData("#define OTHER target(1)", "Macro")]
        [InlineData("#define OTHER target", "Macro")]
        public void DirectiveIdentifiersUsePhysicalMacroDeclarations(string use, string kind)
        {
            var host = Host("/*😀*/ #define target 1\n" + use + (use.StartsWith("#if", StringComparison.Ordinal) ? "\n#endif" : ""));
            var candidate = Assert.Single(Query(host).Status.Candidates);
            Assert.Equal(kind, candidate.Kind); Assert.Equal(15, candidate.Location.Range.Start.Character);
        }
        [Theory]
        [InlineData("#define OTHER(target) target")]
        [InlineData("#define OTHER \"target\"")]
        [InlineData("#define OTHER 1 // target")]
        [InlineData("#define OTHER /* target */ 1")]
        [InlineData("#undef target")]
        public void DirectiveNonUsesCannotMatchGlobalMacro(string use)
        { Assert.Empty(Query(Host("#define target 1\n" + use)).Locations); }
        [Fact]
        public void MultiCompileIsARealPragmaSourceNotDefine()
        {
            var result = Query(Host("// #pragma multi_compile _ target\n#pragma multi_compile _ __ target\n#if target\n#endif"));
            var candidate = Assert.Single(result.Status.Candidates);
            Assert.Equal("ShaderKeyword", candidate.Kind); Assert.Equal("Pragma", candidate.SourceKind);
            Assert.Equal(1, candidate.Location.Range.Start.Line); Assert.Equal(27, candidate.Location.Range.Start.Character);
        }
        [Theory]
        [InlineData("// #pragma multi_compile _ target")]
        [InlineData("#pragma multi_compile_fragment _ target")]
        [InlineData("#pragma multi_compile _ target + OTHER")]
        [InlineData("#pragma multi_compile _ \"target\"")]
        public void KeywordsRequireFiniteExactGrammar(string declaration)
        { Assert.Empty(Query(Host(declaration + "\n#if target\n#endif")).Locations); }
        [Fact]
        public void CompleteAlternativeHeadsRemainIndependentPotentialDeclarations()
        {
            var result = Query(Host("#if A\nOutput target(half4 color, float depth)\n#else\nhalf4 target(half4 color, float depth)\n#endif\n{return color;}\nfloat use(){return target(1,2);}"));
            Assert.Equal(2, result.Status.Candidates.Count);
            Assert.All(result.Status.Candidates, c => { Assert.Equal("AlternativeHeader", c.OwnerKind); Assert.Contains("uncertain", c.Owner); });
        }
        [Theory]
        [InlineData("#if A\nfloat target()\n#else\nfloat other()\n#endif\n{}")]
        [InlineData("#if A\nfloat\n#else\nhalf\n#endif\ntarget() {}")]
        [InlineData("struct Owner {\n#if A\nfloat target()\n#else\nhalf target()\n#endif\n{}\n};")]
        public void AlternativeHeadersDoNotStitchOrEscapeOwners(string declaration)
        { Assert.Empty(Query(Host(declaration + "\nfloat use(){return target();}")).Locations); }
        [Theory]
        [InlineData("INPUT")]
        [InlineData("MERGE")]
        public void StructMacroDefinitionsRequireReachableUniqueConsumer(string name)
        {
            File.WriteAllText(Path.Combine(root, "definitions.hlsl"), "#define INPUT\n#define MERGE(x) float generated;\n");
            string queried = Path.Combine(root, "struct.hlsl");
            string text = "struct S{\nINPUT\nMERGE(TEXCOORD7)\n};";
            File.WriteAllText(queried, text);
            string uri = new Uri(queried).AbsoluteUri; documents.Open(uri, "hlsl", text, 1);
            var header = new DocumentAnalysis(documents.Get(uri)!);
            var consumer = Host("Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n#include \"definitions.hlsl\"\n#include \"struct.hlsl\"\nENDHLSL } } }", "shaderlab");
            ExploratoryDefinitionResult? Run(params DocumentAnalysis[] hosts) => DeclarationMacroNavigation.Query(header, text.IndexOf(name, StringComparison.Ordinal) + 2, new WorkspaceFileProvider(documents), new IncludeConfiguration(root), default, tick => { foreach (var h in hosts) tick(); return hosts; });
            Assert.Null(Run());
            var result = Run(consumer); Assert.NotNull(result); Assert.Single(result!.Locations);
            Assert.EndsWith("definitions.hlsl", result.Locations[0].Uri, StringComparison.Ordinal);
            Assert.Equal(consumer.Document.Uri, result.Status.ContextHostUri);
            documents.Close(consumer.Document.Uri); Assert.False(result.Reads.IsCurrent());
        }
        [Theory]
        [InlineData("#define target 1\n", 1)]
        [InlineData("#if A\n#define target 1\n#else\n#define target 2\n#endif\n", 2)]
        public void ObjectMacroUsesRetainWrittenDefineOrigins(string definitions, int count)
        {
            var host = Host(definitions + "float use(){return target;}");
            var result = Query(host);
            Assert.Equal(count, result.Locations.Count);
            Assert.All(result.Status.Candidates, c => Assert.Equal("Macro", c.Kind));
        }
        [Theory]
        [InlineData("float use(){float target=1;return target;}")]
        [InlineData("struct S{float target;}; float use(S s){return s.target;}")]
        public void ObjectMacroOriginDoesNotOverrideLocalOrMemberOwnership(string body)
        {
            var result = Query(Host("#define target 1\n" + body));
            Assert.DoesNotContain(result.Status.Candidates, c => c.Kind == "Macro");
        }
        [Theory]
        [InlineData("float target(float x){return x;}\nfloat use(){return target(1);}")]
        [InlineData("float target(float x){return x;}\nfloat use(){return 1;}")]
        public void SharedIncludePhysicalFunctionDiscoveryDoesNotPoolPasses(string body)
        {
            var host = Host("Shader \"T\"{SubShader{HLSLINCLUDE\n" + body + "\nENDHLSL\nPass{HLSLPROGRAM\nfloat target(float y){return y;}\nENDHLSL\n}}}", "shaderlab");
            int offset = host.Source.Text.IndexOf(body, StringComparison.Ordinal) + body.LastIndexOf("target", StringComparison.Ordinal);
            var result = ExploratoryDefinition.Query(host, offset, new WorkspaceFileProvider(documents), new IncludeConfiguration(root));
            Assert.Single(result.Locations);
            Assert.Equal(1, result.Locations[0].Range.Start.Line);
        }
        [Fact]
        public void ConsumerGraphIsExplicitUniqueAndRequestLocalWithSharedDiamond()
        {
            string leaf = Path.Combine(root, "leaf.hlsl"); File.WriteAllText(leaf, "#define target 1\n");
            string queried = Path.Combine(root, "header.hlsl"); File.WriteAllText(queried, "#if target\n#endif");
            string uri = new Uri(queried).AbsoluteUri; documents.Open(uri, "hlsl", File.ReadAllText(queried), 1);
            var header = new DocumentAnalysis(documents.Get(uri)!);
            var consumer = Host("Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n#include \"header.hlsl\"\n#include \"leaf.hlsl\"\nENDHLSL } } }", "shaderlab");
            ExploratoryDefinitionResult Run(params DocumentAnalysis[] hosts) => ExploratoryDefinition.Query(header, header.Source.Text.IndexOf("target", StringComparison.Ordinal), new WorkspaceFileProvider(documents), new IncludeConfiguration(root), consumers: tick => { foreach (var h in hosts) { tick(); } return hosts; });
            Assert.Empty(Run().Locations);
            var result = Run(consumer); Assert.Single(result.Locations); Assert.Equal(consumer.Document.Uri, result.Status.ContextHostUri);
            Assert.Equal(3, result.Status.Counters.Files); Assert.True(result.Reads.IsCurrent());
            string secondUri = new Uri(Path.Combine(root, "second.shader")).AbsoluteUri;
            documents.Open(secondUri, "shaderlab", consumer.Source.Text, 1);
            var ambiguous = Run(consumer, new DocumentAnalysis(documents.Get(secondUri)!));
            Assert.Equal("ContextAmbiguous", ambiguous.Status.Outcome); Assert.Empty(ambiguous.Locations); Assert.Equal(2, ambiguous.Status.ContextHostUris.Count);
            documents.Close(consumer.Document.Uri); documents.Open(consumer.Document.Uri, "shaderlab", consumer.Source.Text, 1);
            Assert.False(result.Reads.IsCurrent());
            var fresh = Run(new DocumentAnalysis(documents.Get(consumer.Document.Uri)!));
            File.WriteAllText(leaf, "#define changed 1"); Assert.False(fresh.Reads.IsCurrent());
        }
        [Theory]
        [InlineData(false, false)] [InlineData(false, true)]
        [InlineData(true, false)] [InlineData(true, true)]
        public void OversizedEvidenceWithholdsWithoutMutatingEarlierCandidate(bool pragma, bool prior)
        {
            string oversized = pragma
                ? "#pragma multi_compile _ " + new string(' ', 4070) + "target\n"
                : "#if A\nfloat" + new string(' ', 5000) + " target()\n#else\nfloat" + new string(' ', 5000) + " target()\n#endif\n{}\n";
            if (pragma)
            {
                int arguments = oversized.IndexOf("multi_compile", StringComparison.Ordinal);
                Assert.True(oversized.TrimEnd().Length > 4096);
                Assert.True(oversized.TrimEnd().Length - arguments <= 4096);
            }
            File.WriteAllText(Path.Combine(root, "oversized.hlsl"), oversized);
            var result = Query(Host((prior ? "#define target 1\n" : "") + "#include \"oversized.hlsl\"\nfloat use(){target();}"));
            Assert.Equal(prior ? 1 : 0, result.Status.Candidates.Count);
            Assert.Contains(result.Status.Gaps, g => g.Kind == "UnsupportedHeader");
            if (prior)
            {
                var candidate = Assert.Single(result.Status.Candidates);
                Assert.Equal("Macro", candidate.Kind); Assert.Equal("Define", candidate.SourceKind);
                Assert.Equal("CompilationUnit", candidate.OwnerKind); Assert.Equal("physical preprocessing directive", candidate.Owner);
            }
        }
        [Fact]
        public void ConsumerApiIgnoresNonFileRootsAndFailedGraphLimitsDiscardCandidates()
        {
            var header = Host("#define REF target");
            documents.Open("untitled:unrelated", "shaderlab", "Shader \"T\" {}", 1);
            var unrelated = new DocumentAnalysis(documents.Get("untitled:unrelated")!);
            var ignored = ExploratoryDefinition.Query(header, header.Source.Text.IndexOf("target", StringComparison.Ordinal), new WorkspaceFileProvider(documents), new IncludeConfiguration(root), consumers: tick => new[] { unrelated });
            Assert.Empty(ignored.Locations); Assert.Equal("NoDiscoveredCandidates", ignored.Status.Outcome);
            File.WriteAllText(Path.Combine(root, "deep.hlsl"), string.Concat(Enumerable.Repeat("#if A\n", 65)) + string.Concat(Enumerable.Repeat("#endif\n", 65)));
            var consumer = Host("Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n#include \"host.hlsl\"\n#define target 1\n#include \"deep.hlsl\"\nENDHLSL } } }", "shaderlab");
            var failed = ExploratoryDefinition.Query(header, header.Source.Text.IndexOf("target", StringComparison.Ordinal), new WorkspaceFileProvider(documents), new IncludeConfiguration(root), consumers: tick => new[] { consumer });
            Assert.Equal("ResourceLimit", failed.Status.Outcome); Assert.Empty(failed.Locations); Assert.Empty(failed.Status.Candidates);
            Assert.Contains(failed.Status.Gaps, g => g.Kind == "ResourceLimit");
        }
        public void Dispose() { Directory.Delete(root, true); }
    }
}
