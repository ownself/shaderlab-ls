using System;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class MacroFunctionNavigationTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "macro-navigation-" + Guid.NewGuid().ToString("N"));
        private readonly DocumentStore documents = new();
        private const string Heads = "#if A\n#define WRAP(n,p) Output n(p)\n#else\n#define WRAP(n,p) half4 n(p):SV_TARGET\n#endif\n";
        public MacroFunctionNavigationTests() { Directory.CreateDirectory(root); }
        private ExploratoryDefinitionResult Query(string marked, string heads = Heads, int work = 100000, CancellationToken cancellation = default)
        {
            string text = heads + marked; int offset = text.IndexOf('@'); text = text.Remove(offset, 1);
            string uri = new Uri(Path.Combine(root, "host.hlsl")).AbsoluteUri;
            if (documents.Get(uri) != null) { documents.Close(uri); } documents.Open(uri, "hlsl", text, 1);
            var host = new DocumentAnalysis(documents.Get(uri)!);
            var result = ExploratoryDefinition.QueryCore(host, offset, new WorkspaceFileProvider(documents), new IncludeConfiguration(root), cancellation, 100000, work, 256, 32, 128);
            Assert.Empty(host.RoutedEntries); Assert.Null(host.Guarded);
            return result;
        }
        [Theory]
        [InlineData("WRAP(frag, VertexOutput IN){return @IN;}", "Parameter")]
        [InlineData("WRAP(frag, VertexOutput IN){float3 WorldPosition=IN.pos; return @WorldPosition;}", "Variable")]
        [InlineData("WRAP(frag, VertexOutput IN){{float IN=1; @IN++;} return IN;}", "Variable")]
        [InlineData("WRAP(frag, VertexOutput IN){float local=(VertexOutput)0; return @local;}", "Variable")]
        public void ObservedAlternativeHeadsShareActualArgumentAndBody(string marked, string kind)
        {
            var result = Query(marked);
            Assert.Equal("ExploratoryPotentialMacroFunctionLocal", result.Status.Outcome);
            Assert.Equal(kind, Assert.Single(result.Status.Candidates).Kind);
            Assert.Equal(2, result.Status.MacroHeads.Count);
            Assert.All(result.Status.MacroHeads, h => Assert.Equal("Define", h.SourceKind));
            Assert.Contains("no exhaustiveness", result.Status.Interpretation);
            Assert.Equal(0, result.Status.Sources.Single().Functions);
        }
        [Fact]
        public void ValidatedWrapperPrefixLocalDeclarationNameKeepsOriginalSelfLocation()
        {
            var result = Query("WRAP(frag, float IN){float @local=IN; return local;}");
            Assert.Equal("PhysicalDeclarationSelf", result.Status.Outcome);
            Assert.Equal("local", Assert.Single(result.Status.Candidates).Signature);
            Assert.Single(result.Locations);
        }
        [Theory]
        [InlineData("WorldTangent")]
        [InlineData("WorldBiTangent")]
        public void MultipleOriginalWrapperDeclarationNamesKeepExactSelfSpans(string name)
        {
            string marked = "WRAP(frag, float IN){/*😀*/LodLevelInputData lodLevelInputData = GetLodLevelInputDataInit(); uint _METALLIC = 0; float3 " + (name == "WorldTangent" ? "@" : "") + "WorldTangent=float3(0,0,1)," + (name == "WorldBiTangent" ? "@" : "") + "WorldBiTangent=float3(1,0,0);return IN;}";
            var result = Query(marked);
            Assert.Equal("PhysicalDeclarationSelf", result.Status.Outcome);
            Assert.Equal(name, Assert.Single(result.Status.Candidates).Signature);
            var range = Assert.Single(result.Locations).Range;
            Assert.Equal(marked.IndexOf('@'), range.Start.Character);
            Assert.Equal(range.Start.Character + name.Length, range.End.Character);
        }
        [Theory]
        [InlineData("float @first=0,second=float3();")]
        [InlineData("float @first=0,second=42();")]
        [InlineData("float @first=0,second=42(1);")]
        [InlineData("float @first=0,second=float3(0,);")]
        [InlineData("float @first=0,second=1,second=2;")]
        [InlineData("float @first=0,second;")]
        public void MalformedMultipleWrapperDeclarationsHaveNoSelfLocation(string declaration)
        { Assert.Empty(Query("WRAP(frag, float IN){" + declaration + "return IN;}").Locations); }
        [Fact]
        public void NestedZeroArgumentNamedInitializerCallsAreComplete()
        { Assert.Equal("PhysicalDeclarationSelf", Query("WRAP(frag, float IN){float @first=outer(inner()),second=1;return IN;}").Status.Outcome); }
        [Fact]
        public void ConditionalBodyRetainsPotentialUnionAndNestedShadow()
        {
            var result = Query("WRAP(frag, float IN){\n#if X\nfloat local=1;\n#else\nfloat local=2;\n#endif\nreturn @local;}");
            Assert.Equal(2, result.Locations.Count);
        }
        [Theory]
        [InlineData("#include \"missing.hlsl\"\n", "Unavailable")]
        [InlineData("#include COMPUTED\n", "ComputedInclude")]
        public void UnavailableOrComputedDependencyIsExplicitPotentialEvidence(string include, string gap)
        {
            var result = Query("WRAP(frag, float IN){return @IN;}", Heads + include);
            Assert.Single(result.Locations); Assert.Contains(result.Status.Gaps, g => g.Kind == gap);
            Assert.True(result.Reads.IsCurrent());
            if (gap == "Unavailable")
            {
                File.WriteAllText(Path.Combine(root, "missing.hlsl"), "#define WRAP(n,p) int nope;");
                Assert.False(result.Reads.IsCurrent());
            }
        }
        [Theory]
        [InlineData("#define WRAP(n,p) Output n()")]
        [InlineData("#define WRAP(n,p) Output n(p,p)")]
        [InlineData("#define WRAP(n,p) Output n(#p)")]
        [InlineData("#define WRAP(n,p) Output n(p##x)")]
        [InlineData("#define WRAP(n,p) FORWARD(n,p)")]
        [InlineData("#define WRAP(n,p) Output other(p)")]
        [InlineData("#define WRAP(n,p) Output p(n)")]
        [InlineData("#define WRAP(n,n) Output n(n)")]
        [InlineData("#define WRAP(n,p) Output n(p) {float shadow;}")]
        [InlineData("#define WRAP int unrelated;")]
        public void EveryObservedDefinitionIncludingAfterUseVetoesIncompatibility(string bad)
        {
            var result = Query("WRAP(frag, float IN){return @IN;}\n" + bad + "\n", Heads + "#include \"missing.hlsl\"\n");
            Assert.Empty(result.Locations); Assert.Equal("UnsupportedMacroStructure", result.Status.Outcome);
            Assert.Equal(3, result.Status.MacroHeads.Count);
        }
        [Theory]
        [InlineData("WRAP(frag, float IN){return @IN; if(IN)}")]
        [InlineData("WRAP(frag, float IN){return @IN; [branch]}")]
        [InlineData("WRAP(frag, float IN){return @IN;")]
        [InlineData("WRAP(frag, float IN){return @IN; float Nested(){return IN;}}")]
        [InlineData("WRAP(frag, float IN){\n#if X\nreturn @IN;}\n#endif")]
        [InlineData("WRAP(frag, float IN, float x){return @IN;}")]
        [InlineData("WRAP(frag, float IN=0){return @IN;}")]
        [InlineData("WRAP(frag, float IN){return obj.@IN;}")]
        public void InvalidArgumentsBodiesAndMemberNamesHaveNoLocations(string marked)
        { Assert.Empty(Query(marked).Locations); }
        [Fact]
        public void ErrorAndWorkExhaustionAreAtomicCancellationWins()
        {
            var error = Query("WRAP(frag, float IN){return @IN;}", Heads + "#include \"../Packages/unused\"\n#include \"C:/invalid\"\n");
            Assert.Equal("Error", error.Status.Outcome); Assert.Empty(error.Locations);
            var exhausted = Query("WRAP(frag, float IN){return @IN;}", work: 10);
            Assert.Equal("ResourceLimit", exhausted.Status.Outcome); Assert.Empty(exhausted.Status.MacroHeads); Assert.Empty(exhausted.Locations);
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => Query("WRAP(frag, float IN){return @IN;}", cancellation: cancellation.Token));
        }
        [Theory]
        [InlineData("WRAP(frag, float IN){float local=1; return @local; OPAQUE(IN) NEXT(IN);}")]
        [InlineData("WRAP(frag, float IN){return @IN; broken + ;}")]
        public void CompletePrefixBeforeOpaqueSuffixUsesOnlyOriginalDeclarations(string marked)
        {
            var result = Query(marked);
            Assert.Single(result.Locations);
            Assert.NotNull(Assert.Single(result.Status.Gaps, g => g.Kind == "OpaqueMacroBodySuffix").Site);
        }
        [Theory]
        [InlineData("WRAP(frag, float IN){OPAQUE(IN) NEXT(IN); return @IN;}")]
        [InlineData("WRAP(frag, float IN){float local=1; OPAQUE(@IN) NEXT(IN);}")]
        [InlineData("WRAP(frag, float IN){return @later; OPAQUE(IN) NEXT(IN); float later=1;}")]
        [InlineData("WRAP(frag, float IN){return @IN; OPAQUE(IN) NEXT(IN);")]
        [InlineData("WRAP(frag, float IN){return @IN; OPAQUE(IN) NEXT(IN); float Nested(){return IN;}}")]
        public void OpaqueSuffixCannotSupplyUsesOrDeclarationsOrHideBrokenEnvelope(string marked)
        { Assert.Empty(Query(marked).Locations); }
        [Fact]
        public void CandidateCapAndLateProjectionBudgetDiscardAllEvidence()
        {
            var heads = string.Concat(Enumerable.Repeat("#define WRAP(n,p) float n(p)\n", 129));
            var capped = Query("WRAP(frag, float IN){return @IN;}", heads);
            Assert.Equal("ResourceLimit", capped.Status.Outcome); Assert.Empty(capped.Locations); Assert.Empty(capped.Status.MacroHeads);
            var full = Query("WRAP(frag, float IN){float local=IN;return @local;}");
            var limited = Query("WRAP(frag, float IN){float local=IN;return @local;}", work: full.Status.Counters.Work / 2);
            Assert.Equal("ResourceLimit", limited.Status.Outcome); Assert.Empty(limited.Locations); Assert.Empty(limited.Status.MacroHeads);
        }
        [Fact]
        public void PragmaKeywordCannotProveMacroHeadOrConsumeItsAllowance()
        {
            const string body = "WRAP(frag, float IN){return @IN;}";
            var pragmaOnly = Query(body, "#pragma multi_compile WRAP OTHER\n");
            Assert.Empty(pragmaOnly.Locations); Assert.Empty(pragmaOnly.Status.MacroHeads);
            var mixed = Query(body, Heads + string.Concat(Enumerable.Repeat("#pragma multi_compile WRAP OTHER\n", 129)));
            Assert.Single(mixed.Locations); Assert.Equal(2, mixed.Status.MacroHeads.Count);
            Assert.All(mixed.Status.MacroHeads, h => { Assert.Equal("Macro", h.Kind); Assert.Equal("Define", h.SourceKind); });
        }
        [Theory]
        [InlineData("identifier")]
        [InlineData("extent")]
        [InlineData("branches")]
        public void VariableBinderWorkExhaustionIsAtomicAndCancellationWins(string kind)
        {
            string marked;
            if (kind == "identifier")
            {
                string prefix = new string('a', 20000);
                marked = "WRAP(frag, float IN){float " + prefix + "0=1;float " + prefix + "1=2;return @" + prefix + "1;}";
            }
            else if (kind == "extent")
            { marked = "WRAP(frag, float IN){float local[" + new string('9', 20000) + "];return @IN;}"; }
            else
            {
                string opens = string.Concat(Enumerable.Repeat("#if A\n", 30));
                string closes = string.Concat(Enumerable.Repeat("#endif\n", 30));
                marked = "WRAP(frag, float IN){\n" + opens + "float local=1;return @local;\n" + closes + "}";
            }
            var limited = Query(marked, work: 5000);
            Assert.Equal("ResourceLimit", limited.Status.Outcome);
            Assert.Empty(limited.Locations); Assert.Empty(limited.Status.Candidates); Assert.Empty(limited.Status.MacroHeads);
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => Query(marked, work: 5000, cancellation: cancellation.Token));
        }
        [Theory]
        [InlineData("identifier")]
        [InlineData("extent")]
        [InlineData("branches")]
        public void BinderVariableOperationsChargeNavigationCallback(string kind)
        {
            string text;
            if (kind == "identifier")
            {
                string prefix = new string('a', 10000);
                text = "float f(){float " + prefix + "0=1;float " + prefix + "1=2;return " + prefix + "1;}";
            }
            else if (kind == "extent") { text = "float f(){float local[" + new string('9', 10000) + "];return 1;}"; }
            else { text = "float f(){\n" + string.Concat(Enumerable.Repeat("#if A\n", 30)) + "float local=1;return local;\n" + string.Concat(Enumerable.Repeat("#endif\n", 30)) + "}"; }
            var parse = ShaderLab.Syntax.Hlsl.HlslParser.Parse(new ShaderLab.Text.TextSnapshot(text, 1));
            int work = 0;
            Assert.Throws<InvalidOperationException>(() => ShaderLab.Semantics.HlslBinder.Bind(parse, navigationWork: () =>
            { if (++work > 1000) { throw new InvalidOperationException("test navigation budget"); } }));
            Assert.Equal(1001, work);
            using var cancellation = new CancellationTokenSource(); work = 0;
            Assert.Throws<OperationCanceledException>(() => ShaderLab.Semantics.HlslBinder.Bind(parse, cancellation.Token, () =>
            { if (++work == 100) { cancellation.Cancel(); } }));
        }
        [Fact]
        public void PhysicalParameterUtf16ProvenanceSurvivesLeadingNonBmpText()
        {
            var result = Query("WRAP(frag, VertexOutput IN){return @IN;}", "// 😀\n" + Heads);
            var location = Assert.Single(result.Locations);
            Assert.Equal(24, location.Range.Start.Character); Assert.Equal(26, location.Range.End.Character);
        }
        [Fact]
        public void ObservedScopeNeutralStatementsPermitOriginalTailLocalAndParameter()
        {
            const string effects = "#define SNOW(d) ComputeSnow(d.positionWS,d.albedo);\n#define LIGHT(d,c) [branch] if(flag==1){float shadow=1; [branch] if(Q()>1){c=P(d,shadow);}else if(Q()==1){c=B(d);}else{c=L(d);}}else{float shadow=1; if(Q()>0){c=B(d);}else{c=L(d);}}\n";
            foreach (string use in new[] { "color", "IN" })
            {
                var result = Query("WRAP(frag, float IN){float color=1; SNOW(IN) LIGHT(IN,color); return @" + use + ";}", Heads + effects);
                Assert.Single(result.Locations);
                Assert.Equal(2, result.Status.StatementEffects.Count);
                Assert.Equal("PotentialMacroTailOrigin", result.Status.Outcome);
            }
        }
        [Theory]
        [InlineData("GLOBALSNOWLOW(@lodLevelInputData) URPPBRORLAMBERT(lodLevelInputData,color);", "lodLevelInputData")]
        [InlineData("GLOBALSNOWLOW(lodLevelInputData) URPPBRORLAMBERT(@lodLevelInputData,color);", "lodLevelInputData")]
        [InlineData("GLOBALSNOWLOW(lodLevelInputData) URPPBRORLAMBERT(lodLevelInputData,@color);", "color")]
        public void OriginalInvocationArgumentsKeepExactLexicalOrigins(string calls, string name)
        {
            const string effects = "#define GLOBALSNOWLOW(d) Snow(d.positionWS,d.albedo);\n#define URPPBRORLAMBERT(d,c) if(flag){c=P(d);}else{c=L(d);}\n";
            string marked = "WRAP(frag, float IN){float lodLevelInputData=IN;float color=1;" + calls + "return color;}";
            var result = Query(marked, Heads + effects);
            Assert.Equal("PotentialMacroArgumentOrigin", result.Status.Outcome);
            Assert.Equal(name, Assert.Single(result.Status.Candidates).Signature);
            Assert.Equal(marked.IndexOf(name + "="), Assert.Single(result.Locations).Range.Start.Character);
            Assert.Contains("not proof of expanded use", result.Status.Interpretation);
            Assert.NotEmpty(result.Status.StatementEffects);
        }
        [Theory]
        [InlineData("{float IN=1; M(@IN);}", "Variable")]
        [InlineData("{float IN=1;} M(@IN);", "Parameter")]
        [InlineData("M(@IN); float IN=1;", "Parameter")]
        [InlineData("M(/* comment */ @IN);", "Parameter")]
        public void InvocationArgumentsUseOriginalAncestorScopeBeforeInvocation(string body, string kind)
        {
            var result = Query("WRAP(frag,float IN){" + body + "return IN;}", Heads + "#define M(d) F(d,d);\n");
            Assert.Equal("PotentialMacroArgumentOrigin", result.Status.Outcome);
            Assert.Equal(kind, Assert.Single(result.Status.Candidates).Kind);
        }
        [Theory]
        [InlineData("M(@later); float later=1;", "#define M(d) F(d);\n")]
        [InlineData("{float hidden=1;} M(@hidden);", "#define M(d) F(d);\n")]
        [InlineData("M(@IN,IN);", "#define M(d) F(d);\n")]
        [InlineData("M(@IN+1);", "#define M(d) F(d);\n")]
        [InlineData("M(@IN.field);", "#define M(d) F(d);\n")]
        [InlineData("M(@IN);", "#define M(d) F(1);\n")]
        [InlineData("M(@IN);", "#define M(d) F(d);\n#define M(d,e) F(d,e);\n")]
        [InlineData("M(@IN);", "#define M(d) F(d);\n#define M(d) float d;\n")]
        [InlineData("M(@IN);", "#define M(d) F(d##x);\n")]
        [InlineData("M(@IN);", "#define M(d) F(#d);\n")]
        [InlineData("M(\"@IN\");", "#define M(d) F(d);\n")]
        public void UnsupportedInvocationArgumentsDoNotInventOrigins(string body, string effects)
        { Assert.Empty(Query("WRAP(frag,float IN){" + body + "return IN;}", Heads + effects).Locations); }
        [Fact]
        public void ArgumentOriginsKeepBranchAlternativesMissingDependenciesAndMacroHeadDistinct()
        {
            const string effects = "#include \"missing.hlsl\"\n#define M(d) F(d);\n";
            var result = Query("WRAP(frag,float IN){\n#if X\nfloat value=1;\n#else\nfloat value=2;\n#endif\nM(@value);return IN;}", Heads + effects);
            Assert.Equal("PotentialMacroArgumentOrigin", result.Status.Outcome);
            Assert.Equal(2, result.Locations.Count);
            Assert.Contains(result.Status.Gaps, g => g.Kind == "Unavailable");
            var head = Query("WRAP(frag,float IN){@M(IN);return IN;}", Heads + effects);
            Assert.NotEqual("PotentialMacroArgumentOrigin", head.Status.Outcome);
            Assert.All(head.Status.Candidates, c => Assert.Equal("Define", c.SourceKind));
        }
        [Fact]
        public void ArgumentBudgetFailureDiscardsAllEvidenceAndCancellationWins()
        {
            const string marked = "WRAP(frag,float IN){M(@IN);return IN;}";
            const string heads = Heads + "#define M(d) F(d);\n";
            var good = Query(marked, heads);
            Assert.Equal("PotentialMacroArgumentOrigin", good.Status.Outcome);
            var limited = Query(marked, heads, good.Status.Counters.Work - 1);
            Assert.Equal("ResourceLimit", limited.Status.Outcome);
            Assert.Empty(limited.Locations); Assert.Empty(limited.Status.Candidates);
            Assert.Empty(limited.Status.StatementEffects); Assert.Empty(limited.Status.MacroHeads);
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => Query(marked, heads, 1, cancellation.Token));
        }
        [Theory]
        [InlineData("#define M(d) float color;\n")]
        [InlineData("#define M(d) if(Q())\n")]
        [InlineData("#define M(d) if(Q()){float shadow=1;}else{ broken + ; }\n")]
        [InlineData("#define M(d) if(Q()){float shadow=1;}else{float nested(){return 1;}}\n")]
        [InlineData("#define M(d) Compute(d.field);\n#define Compute(x) float IN;\n")]
        [InlineData("#define M(d) Compute(d.field);\n#define field x\n")]
        [InlineData("#define M(d) Compute(d);\n#define IN changed\n")]
        [InlineData("#define M(T,n) T n;\n")]
        [InlineData("#define M(d) Compute(d);\n#define M(d) } {\n")]
        public void UnsafeObservedStatementEffectsWithholdTail(string definitions)
        {
            var result = Query("WRAP(frag, float IN){float color=1; M(IN) return @IN;}", Heads + definitions);
            Assert.Empty(result.Locations);
        }
        [Theory]
        [InlineData("return @IN; broken + ;")]
        [InlineData("return @IN; float nested(){return 1;}")]
        [InlineData("return @IN; if(IN)")]
        public void StatementEffectsDoNotHideMalformedTail(string tail)
        {
            Assert.Empty(Query("WRAP(frag, float IN){M(IN) " + tail + "}", Heads + "#define M(d) Compute(d);\n").Locations);
        }
        [Fact]
        public void TailOriginKeepsPrefixMacrosExplicitlyUnmodeledAndRequiresBothCrossedEffects()
        {
            const string heads = "#define PREFIX(x) float unrelated;\n#define SNOW(x) C(x);\n#define LIGHT(x,c) if(Q()){float shadow=1; c=C(x);}else{c=C(x); }\n";
            var result = Query("WRAP(f,float IN){PREFIX(IN);float color=1;SNOW(IN) LIGHT(IN,color);return F(@color);}", Heads + heads);
            Assert.Single(result.Locations); Assert.Equal("PotentialMacroTailOrigin", result.Status.Outcome);
            Assert.Equal(2, result.Status.StatementEffects.Count);
            Assert.Contains(result.Status.Gaps, g => g.Kind == "UnmodeledPhysicalPrefixMacro");
            Assert.All(result.Status.StatementEffects, e => Assert.Equal(result.Status.Sources.Single().Uri, e.Definition.Uri));
            var bad = Query("WRAP(f,float IN){PREFIX(IN);float color=1;SNOW(IN) LIGHT(IN,color);return @color;}", Heads + heads + "#define LIGHT(x,c) float escaped;\n");
            Assert.Empty(bad.Locations); Assert.Empty(bad.Status.StatementEffects);
        }
        [Theory]
        [InlineData("#define M(x) \\\nC(x);\n", true)]
        [InlineData("#define M(x) \\\r\nC(x);\n", true)]
        [InlineData("#define M(x) fo\\no(x);\n", false)]
        [InlineData("#define M(x) C(x) +\\n+;\n", false)]
        [InlineData("#define M(x) //comment\\\nC(x);\n", false)]
        [InlineData("#define M(x) if(){C(x);}\n", false)]
        [InlineData("#define M(x) if(Q()) C(x);\n", false)]
        public void TailContinuationAndControlCompleteness(string definition, bool supported)
        {
            var result = Query("WRAP(f,float IN){M(IN) return @IN;}", Heads + definition);
            Assert.Equal(supported, result.Locations.Count == 1);
        }
        [Fact]
        public void TailBudgetFailureClearsEffectsAndCancellationWins()
        {
            const string body = "WRAP(f,float IN){M(IN) return @IN;}";
            const string heads = Heads + "#define M(x) C(x);\n";
            var full = Query(body, heads); Assert.Single(full.Locations);
            var limited = Query(body, heads, full.Status.Counters.Work / 2);
            Assert.Equal("ResourceLimit", limited.Status.Outcome); Assert.Empty(limited.Status.StatementEffects);
            Assert.Empty(limited.Status.MacroHeads); Assert.Empty(limited.Locations);
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            Assert.Throws<OperationCanceledException>(() => Query(body, heads, 1, cancel.Token));
        }
        [Theory]
        [InlineData("if(flag) BAD(IN);")]
        [InlineData("if(flag) C(IN); else BAD(IN);")]
        [InlineData("while(flag) BAD(IN);")]
        public void CrossedObservedMacroInUnbracedControlCannotEscapeSummary(string control)
        {
            var result = Query("WRAP(f,float IN){M(IN) " + control + " return @IN;}", Heads + "#define M(x) C(x);\n#define BAD(x) C(x);\n#define BAD(x) float escaped;\n");
            Assert.Empty(result.Locations); Assert.Empty(result.Status.StatementEffects);
        }
        [Fact]
        public void LateTokenAndEvidenceLimitsDiscardPreviouslyAccumulatedEffects()
        {
            string huge = "#define HUGE(x) C(" + string.Join(",", Enumerable.Repeat("x", 2100)) + ");\n";
            var tokenLimit = Query("WRAP(f,float IN){M(IN) HUGE(IN);return @IN;}", Heads + "#define M(x) C(x);\n" + huge);
            Assert.Equal("ResourceLimit", tokenLimit.Status.Outcome);
            Assert.Empty(tokenLimit.Status.StatementEffects); Assert.Empty(tokenLimit.Status.Candidates);
            Assert.Empty(tokenLimit.Status.MacroHeads); Assert.Empty(tokenLimit.Locations);
            string calls = string.Concat(Enumerable.Repeat("M(IN);", 129));
            var evidenceLimit = Query("WRAP(f,float IN){M(IN) " + calls + "return @IN;}", Heads + "#define M(x) C(x);\n");
            Assert.Equal("ResourceLimit", evidenceLimit.Status.Outcome);
            Assert.Empty(evidenceLimit.Status.StatementEffects); Assert.Empty(evidenceLimit.Status.Candidates);
            Assert.Empty(evidenceLimit.Status.MacroHeads); Assert.Empty(evidenceLimit.Locations);
        }
        public void Dispose() { Directory.Delete(root, true); }
    }
}
