using System;
using System.IO;
using System.Linq;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class PhysicalDeclarationNavigationTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "physical-declaration-" + Guid.NewGuid().ToString("N"));
        public PhysicalDeclarationNavigationTests() { Directory.CreateDirectory(root); }
        private ExploratoryDefinitionResult Query(string marked, int work = 100000)
        {
            int offset = marked.IndexOf('@'); var documents = new DocumentStore();
            string uri = new Uri(Path.Combine(root, "host.hlsl")).AbsoluteUri;
            documents.Open(uri, "hlsl", marked.Remove(offset, 1), 1);
            return ExploratoryDefinition.QueryCore(new DocumentAnalysis(documents.Get(uri)!), offset, new WorkspaceFileProvider(documents), new IncludeConfiguration(root), default, 100000, work, 256, 32, 128);
        }
        [Theory]
        [InlineData("struct S{float field;};float f(S receiver){return receiver.@field;}")]
        [InlineData("struct S{float field;};float f(){S receiver;return receiver.@field;}")]
        [InlineData("#define WRAP(n,p) float n(p)\nstruct S{float field;};WRAP(f,S receiver){return receiver.@field;}")]
        public void OriginalDeclaredReceiverTypeFindsOriginalField(string text)
        {
            var result = Query(text);
            Assert.Equal("PotentialPhysicalStructField", result.Status.Outcome);
            Assert.Equal("float field;", Assert.Single(result.Status.Candidates).Signature);
        }
        [Theory]
        [InlineData("float4 value;float f(){return @value.xy;}", false)]
        [InlineData("float4 value;float f(){return value.@xy;}", true)]
        [InlineData("#define WRAP(n,p) float n(p)\nfloat3 value;WRAP(f,float input){return @value.xyz;}", false)]
        [InlineData("#define WRAP(n,p) float n(p)\nfloat3 value;WRAP(f,float input){return value.@xyz;}", true)]
        public void BareGlobalVectorUsesOriginalWrittenDeclaration(string text, bool selection)
        {
            var result = Query(text);
            Assert.Equal(selection ? "PotentialPhysicalReceiverOrigin" : "PotentialPhysicalGlobal", result.Status.Outcome);
            Assert.Single(result.Locations);
            Assert.Equal("Global", Assert.Single(result.Status.Candidates).Kind);
            Assert.Single(result.Status.PhysicalSwizzles);
        }
        [Theory]
        [InlineData("@value.xy", false)]
        [InlineData("value.@zw", true)]
        public void FirstPhysicalBufferFieldSupportsGlobalVectorOrigin(string use, bool selection)
        {
            var result = Query("#define CBUFFER_START(n) cbuffer n {\n#define CBUFFER_END };\n#define WRAP(n,p) float n(p)\nCBUFFER_START(Material)\nfloat4 value;\nOPAQUE\nfloat other;\nCBUFFER_END\nTexture2D texture;\nWRAP(f,float input){return " + use + ";}");
            Assert.Equal(selection ? "PotentialPhysicalReceiverOrigin" : "PotentialPhysicalGlobal", result.Status.Outcome);
            Assert.Equal("float4 value;", Assert.Single(result.Status.Candidates).Signature);
            Assert.Contains(result.Status.Gaps, gap => gap.Kind == "OpaquePhysicalBufferContent");
        }
        [Fact]
        public void ConditionalGlobalVectorsUnionAndRetainAliasUncertainty()
        {
            var result = Query("#if STEREO\n#define value stereoValues[index]\n#else\nfloat3 value;\n#endif\n#if OTHER\nhalf4 value;\n#endif\nfloat f(){return value.@xyz;}");
            Assert.Equal("PotentialPhysicalReceiverOrigin", result.Status.Outcome);
            Assert.Equal(2, result.Locations.Count);
            Assert.Equal(new[] { "float3.xyz -> float3", "half4.xyz -> half3" }, result.Status.PhysicalSwizzles);
            Assert.Contains(result.Status.Gaps, gap => gap.Kind == "PotentialMacroAlias" && gap.Site != null);
        }
        [Theory]
        [InlineData("float3 value;", "@value.xw")]
        [InlineData("float4 value;", "value.@xr")]
        [InlineData("float4 value;", "@value.xy[0]")]
        [InlineData("float4 value;", "value.@xy.z")]
        [InlineData("float4 value;", "@value.xy()")]
        [InlineData("float4 value[2];", "value.@xy")]
        [InlineData("float4 value;\n#if A\nOther value;\n#endif\n", "value.@xy")]
        public void UnsupportedGlobalVectorAlternativesAndSuffixesCannotSupplyOrigins(string declarations, string use)
        { Assert.Empty(Query(declarations + "float f(){return " + use + ";}").Locations); }
        [Theory]
        [InlineData("float f(){return value.@xy;float4 value;}")]
        [InlineData("float f(){\n#if A\nOther value;\n#endif\nreturn value.@xy;}")]
        [InlineData("float f(Texture2D value){return value.@xy;}")]
        public void UncertainOrUnsupportedLocalShadowNeverFallsBackToGlobalVector(string body)
        { Assert.Empty(Query("float4 value;" + body).Locations); }
        [Theory]
        [InlineData("Texture2D other, value;", "@value.xy")]
        [InlineData("Texture2D other, value;", "value.@xy")]
        [InlineData("float4 other, value[2];", "@value.xy")]
        [InlineData("float4 other, value[2];", "value.@xy")]
        [InlineData("float4 other, value = ;", "@value.xy")]
        [InlineData("float4 other, value = ;", "value.@xy")]
        public void SecondaryGlobalDeclaratorVetoesDerivedVectorOrigins(string alternative, string use)
        {
            var result = Query("float4 value;\n#if A\n" + alternative + "\n#endif\nfloat f(){return " + use + ";}");
            Assert.Empty(result.Locations);
            Assert.Empty(result.Status.PhysicalSwizzles);
        }
        [Theory]
        [InlineData("Texture2D other, value;")]
        [InlineData("float4 other, value[2];")]
        public void SecondaryBufferDeclaratorVetoesDerivedVectorOrigins(string alternative)
        {
            var result = Query(BufferHeads + "#define WRAP(n,p) float n(p)\nfloat4 value;\nCBUFFER_START(B)\n" + alternative + "\nCBUFFER_END\nTexture2D texture;\nWRAP(f,float input){return value.@xy;}");
            Assert.Empty(result.Locations);
            Assert.Empty(result.Status.PhysicalSwizzles);
        }
        [Theory]
        [InlineData("@value.xy")]
        [InlineData("value.@xy")]
        public void InitializerReferenceIsNotSameNameGlobalAlternative(string use)
        {
            var result = Query("float4 value;\nTexture2D other = value;\nTexture2D first, second = value;\nfloat f(){return " + use + ";}");
            Assert.Equal("float4 value;", Assert.Single(result.Status.Candidates).Signature);
            Assert.Equal("float4.xy -> float2", Assert.Single(result.Status.PhysicalSwizzles));
        }
        [Fact]
        public void SecondaryGlobalDeclaratorDoesNotChangeNonSelectionContract()
        {
            var result = Query("float4 value;\n#if A\nTexture2D other, value;\n#endif\nfloat f(){return @value;}");
            Assert.Equal("float4 value;", Assert.Single(result.Status.Candidates).Signature);
        }
        [Fact]
        public void GlobalVectorBudgetFailureClearsAllDerivedEvidence()
        {
            const string text = "#define WRAP(n,p) float n(p)\nfloat4 value;WRAP(f,float input){return value.@xy;}";
            var complete = Query(text);
            Assert.Single(complete.Locations);
            var limited = Query(text, complete.Status.Counters.Work - 1);
            Assert.Equal("ResourceLimit", limited.Status.Outcome);
            Assert.Empty(limited.Locations);
            Assert.Empty(limited.Status.Candidates);
            Assert.Empty(limited.Status.PhysicalSwizzles);
        }
        [Fact]
        public void UnsupportedBufferAlternativeVetoesGlobalVectorOrigins()
        {
            var result = Query(BufferHeads + "#define WRAP(n,p) float n(p)\nCBUFFER_START(A)\nfloat4 value;\nCBUFFER_END\nTexture2D texture;\nCBUFFER_START(B)\nfloat4 value[2];\nCBUFFER_END\nWRAP(f,float input){return value.@xy;}");
            Assert.Empty(result.Locations);
            Assert.Empty(result.Status.PhysicalSwizzles);
        }
        [Fact]
        public void LocalVectorShadowPrecedesSameNameGlobal()
        {
            var result = Query("float4 value;float f(float3 value){return value.@xy;}");
            Assert.Equal("Parameter", Assert.Single(result.Status.Candidates).Kind);
            Assert.Equal("float3.xy -> float2", Assert.Single(result.Status.PhysicalSwizzles));
        }
        [Fact]
        public void UnrelatedTrailingOpaqueMemberPreservesEarlierField()
        {
            var result = Query("struct S{float field;UNITY_INSTANCE_ID\n};float f(S receiver){return receiver.@field;}");
            Assert.Single(result.Locations);
        }
        [Theory]
        [InlineData("float value;float unrelated(float value){return value;}float f(){return @value;}")]
        [InlineData("float value;float unrelated(){float value;return value;}float f(){return @value;}")]
        [InlineData("float value;float f(){{float value;}return @value;}")]
        [InlineData("float value;float f(){{float value;}{return @value;}}")]
        [InlineData("float value;float f(){for(int value=0;value<1;value++){}return @value;}")]
        [InlineData("#define WRAP(n,p) float n(p)\nfloat value;float unrelated(float value){return value;}WRAP(f,float input){return @value;}")]
        [InlineData("#define WRAP(n,p) float n(p)\nfloat value;WRAP(f,float input){{float value;}return @value;}")]
        [InlineData("#define WRAP(n,p) float n(p)\nfloat value;WRAP(f,float input){for(int value=0;value<1;value++){}return @value;}")]
        [InlineData("#define WRAP(n,p) float n(p)\nfloat value;WRAP(f,float input){if(input){float value;}else{return @value;}}")]
        [InlineData("#define WRAP(n,p) float n(p)\nfloat value;WRAP(f,float input){{float value;}{return @value;}}")]
        public void UnrelatedLexicalScopesDoNotShadowOrdinaryGlobal(string text)
        {
            var result = Query(text);
            Assert.Equal("PotentialPhysicalGlobal", result.Status.Outcome);
            Assert.Equal("float value;", Assert.Single(result.Status.Candidates).Signature);
        }
        [Theory]
        [InlineData("float value;float f(float value){return @value;}")]
        [InlineData("float value;float f(){float value;{return @value;}}")]
        [InlineData("float value;float f(){return @value;float value;}")]
        [InlineData("float value;float f(){\n#if A\nfloat value;\n#endif\nreturn @value;}")]
        [InlineData("float value;float f(){return @value;\n#if A\nfloat value;\n#endif\n}")]
        [InlineData("float value;float f(){BROKEN(x) NEXT(x);return @value;}")]
        [InlineData("#define WRAP(n,p) float n(p)\nfloat value;WRAP(f,float input){return @value;float value;}")]
        public void ActualOrUncertainLexicalShadowsPreventGlobalFallback(string text)
        { Assert.Empty(Query(text).Locations); }
        [Fact]
        public void WrapperAncestorLocalStillPrecedesGlobalOrigin()
        {
            var result = Query("#define WRAP(n,p) float n(p)\nfloat value;WRAP(f,float input){float value;{return @value;}}");
            Assert.Equal("ExploratoryPotentialMacroFunctionLocal", result.Status.Outcome);
            Assert.Equal("float value;WRAP(f,float input){float ".Length, Assert.Single(result.Locations).Range.Start.Character);
        }
        [Theory]
        [InlineData("struct S(int x){float field;};")]
        [InlineData("struct S(int x{float field;};")]
        [InlineData("struct S : Base{float field;};")]
        [InlineData("struct S::Nested{float field;};")]
        [InlineData("struct S<T>{float field;};")]
        [InlineData("struct\n#if A\nS\n#endif\n{float field;};")]
        [InlineData("struct S{float field;UNRELATED(\n};")]
        [InlineData("struct S{float field;UNRELATED[\n};")]
        public void UnsupportedOriginalStructOwnersCannotSupplyFields(string declaration)
        {
            var result = Query(declaration + "float f(S receiver){return receiver.@field;}");
            Assert.Empty(result.Locations);
        }
        [Fact]
        public void ConditionalLocalTypesUnionRatherThanFirstMatch()
        {
            var result = Query("struct S{float field;};struct T{half field;};float f(){\n#if A\nS receiver;\n#else\nT receiver;\n#endif\nreturn receiver.@field;}");
            Assert.Equal(2, result.Locations.Count);
        }
        [Fact]
        public void AllObservedStructAlternativesAreRetained()
        {
            var result = Query("#if A\nstruct S{float field;};\n#else\nstruct S{half field;};\n#endif\nfloat f(S receiver){return receiver.@field;}");
            Assert.Equal(2, result.Locations.Count);
        }
        [Fact]
        public void OrdinaryGlobalUsesPhysicalHeaderAndMissingReadIsTracked()
        {
            var result = Query("#include \"missing.hlsl\"\nfloat _GlowActiveTime;float f(){return @_GlowActiveTime;}");
            Assert.Equal("PotentialPhysicalGlobal", result.Status.Outcome);
            Assert.Equal("float _GlowActiveTime;", Assert.Single(result.Status.Candidates).Signature);
            Assert.True(result.Reads.IsCurrent()); File.WriteAllText(Path.Combine(root, "missing.hlsl"), "float other;"); Assert.False(result.Reads.IsCurrent());
        }
        [Theory]
        [InlineData("float value;float f(){float value;return @value;}")]
        [InlineData("float value;float f(){return @value;float value;}")]
        [InlineData("float value;float f(){BROKEN(x) NEXT(x);return @value;}")]
        [InlineData("struct S{float field;};float f(S receiver){return receiver.field.@field;}")]
        [InlineData("struct S{float field;};float f(S receiver){return receiver.@field.x;}")]
        [InlineData("struct S{float field[2];};float f(S receiver){return receiver.@field;}")]
        [InlineData("float value;float f(){return 0;}// @value")]
        [InlineData("struct S{float field;};float f(S receiver[2]){return receiver.@field;}")]
        [InlineData("struct S{float field;};float f(){unknown receiver;BROKEN(x) NEXT(x);return receiver.@field;}")]
        [InlineData("struct S{\n#if A\nfloat\n#else\nhalf\n#endif\nfield;};float f(S receiver){return receiver.@field;}")]
        public void UnknownShadowRecoveryChainsArraysAndCommentsCannotSupplyCandidates(string text)
        { Assert.Empty(Query(text).Locations); }
        [Fact]
        public void ExhaustionClearsEveryStagedCandidate()
        {
            const string text = "struct S{float field;};float f(S receiver){return receiver.@field;}";
            var full = Query(text); Assert.Single(full.Locations);
            var limited = Query(text, full.Status.Counters.Work - 1);
            Assert.Equal("ResourceLimit", limited.Status.Outcome); Assert.Empty(limited.Locations); Assert.Empty(limited.Status.Candidates); Assert.Empty(limited.Status.MacroHeads);
        }
        [Theory]
        [InlineData("struct S{float4 field;};float f(S receiver){return receiver.@field.xy;}", false)]
        [InlineData("struct S{float3 field;};float f(S receiver){return receiver.field.@xyz;}", true)]
        public void TrailingVectorSelectionNavigatesOriginalFieldNotInventedSwizzleDeclaration(string text, bool swizzle)
        {
            var result = Query(text);
            Assert.Equal(swizzle ? "PotentialPhysicalReceiverOrigin" : "PotentialPhysicalStructField", result.Status.Outcome);
            if (swizzle)
            {
                Assert.Equal("float3 field;", Assert.Single(result.Status.Candidates).Signature);
                Assert.Single(result.Locations);
                Assert.Contains("never declarations of the selection", result.Status.Interpretation);
                Assert.Equal("float3.xyz -> float3", Assert.Single(result.Status.PhysicalSwizzles));
            }
            else { Assert.Equal("float4 field;", Assert.Single(result.Status.Candidates).Signature); }
        }
        [Theory]
        [InlineData("float3", "xw")]
        [InlineData("float4", "xr")]
        [InlineData("float4", "xyzwx")]
        [InlineData("float4", "xy()")]
        [InlineData("float4", "xy[0]")]
        [InlineData("float4", "xy.z")]
        [InlineData("Other", "xy")]
        public void InvalidOrInferredTrailingSelectionCannotSupplyField(string type, string suffix)
        { Assert.Empty(Query("struct S{" + type + " field;};float f(S receiver){return receiver.@field." + suffix + ";}").Locations); }
        [Fact]
        public void SwizzlePreservesEveryWrittenTypeAlternative()
        {
            var result = Query("#if A\nstruct S{float4 field;};\n#else\nstruct S{half3 field;};\n#endif\nfloat f(S receiver){return receiver.field.@xy;}");
            Assert.Equal("PotentialPhysicalReceiverOrigin", result.Status.Outcome);
            Assert.Equal(2, result.Locations.Count);
            Assert.All(result.Status.Candidates, candidate => Assert.Equal("Field", candidate.Kind));
            Assert.Equal(new[] { "float4.xy -> float2", "half3.xy -> half2" }, result.Status.PhysicalSwizzles);
        }
        [Theory]
        [InlineData("float4 f(float4 color){return color.@rgb;}", "float4.rgb -> float3")]
        [InlineData("float4 f(){half3 color;return color.@xyz;}", "half3.xyz -> half3")]
        [InlineData("float4 f(float2 color){return color.@st;}", "float2.st -> float2")]
        [InlineData("#define WRAP(n,p) float4 n(p)\nWRAP(f,float4 color){return color.@rgb;}", "float4.rgb -> float3")]
        [InlineData("#define WRAP(n,p) float4 n(p)\n#define SNOW(p) Apply(p);\nWRAP(f,float4 color){SNOW(color) return color.@rgb;}", "float4.rgb -> float3")]
        public void BareVectorSelectionReturnsOriginalLocalOrParameter(string text, string description)
        {
            var result = Query(text);
            Assert.Equal("PotentialPhysicalReceiverOrigin", result.Status.Outcome);
            Assert.Single(result.Locations);
            Assert.Contains(Assert.Single(result.Status.Candidates).Kind, new[] { "Local", "Parameter" });
            Assert.Equal(description, Assert.Single(result.Status.PhysicalSwizzles));
        }
        [Theory]
        [InlineData("float2 color;return color.@rgb;")]
        [InlineData("float4 color;return color.@xr;")]
        [InlineData("float3 color;return color.@w;")]
        [InlineData("float4 color[2];return color.@rgb;")]
        [InlineData("float4 color;return color.@rgb.x;")]
        [InlineData("float4 color;return color.@rgb[0];")]
        [InlineData("return color.@rgb;float4 color;")]
        [InlineData("float4 color;float4 color;return color.@rgb;")]
        [InlineData("\n#if A\nfloat4 color;\n#else\nfloat2 color;\n#endif\nreturn color.@rgb;")]
        public void UnsupportedBareSelectionsDoNotInventOrigins(string body)
        {
            var result = Query("float4 f(){" + body + "}");
            Assert.Empty(result.Locations);
            Assert.Empty(result.Status.PhysicalSwizzles);
        }
        [Theory]
        [InlineData("float4 color;return color.@rgb;float4 color;")]
        [InlineData("float4 color;\n#if A\nfloat4 color;\n#endif\nreturn color.@rgb;")]
        [InlineData("\n#if A\nfloat4 color;\n#endif\n#if B\nfloat4 color;\n#endif\nreturn color.@rgb;")]
        [InlineData("\n#if A\nfloat4 color;\n#if B\nfloat4 color;\n#endif\n#endif\nreturn color.@rgb;")]
        [InlineData("float4 color;return color.@rgb;\n#if A\nfloat4 color;\n#endif\n")]
        public void OverlappingOrLaterSameScopeDeclarationsVetoBareOrigins(string body)
        {
            foreach (string text in new[] {
                "float4 f(){" + body + "}",
                "#define WRAP(n,p) float4 n(p)\nWRAP(f,float input){" + body + "}",
                "#define WRAP(n,p) float4 n(p)\n#define SNOW(p) Apply(p);\nWRAP(f,float input){SNOW(input) " + body + "}" })
            {
                var result = Query(text);
                Assert.True(result.Locations.Count == 0, text + " OUTCOME " + result.Status.Outcome);
                Assert.Empty(result.Status.PhysicalSwizzles);
            }
        }
        [Theory]
        [InlineData("float4 color;{half3 color;return color.@rgb;}")]
        [InlineData("float4 color;{half3 color;}return color.@rgb;")]
        public void DifferentLexicalScopesDoNotCreateDuplicateVeto(string body)
        {
            var result = Query("float4 other(){float4 color;return color;}float4 f(){" + body + "}");
            Assert.Single(result.Locations);
            Assert.Single(result.Status.PhysicalSwizzles);
        }
        [Theory]
        [InlineData("")]
        [InlineData("#define WRAP(n,p) float4 n(p)\n")]
        public void ExclusiveSiblingDeclarationsRemainValidBeforeAndAfterTail(string wrapper)
        {
            string header = wrapper.Length == 0 ? "float4 f(float input)" : "WRAP(f,float input)";
            string body = "\n#if A\nfloat4 color;\n#else\nhalf3 color;\n#endif\nreturn color.@rgb;";
            var result = Query(wrapper + header + "{" + body + "}");
            Assert.Equal(2, result.Locations.Count);
            Assert.Equal(2, result.Status.PhysicalSwizzles.Count);
            if (wrapper.Length != 0)
            {
                result = Query(wrapper + "#define SNOW(p) Apply(p);\n" + header + "{SNOW(input) " + body + "}");
                Assert.Equal(2, result.Locations.Count);
                Assert.Equal(2, result.Status.PhysicalSwizzles.Count);
            }
        }
        [Fact]
        public void BareSelectionRetainsEveryValidConditionalType()
        {
            var result = Query("float4 f(){\n#if A\nfloat4 color;\n#else\nhalf3 color;\n#endif\nreturn color.@rgb;}");
            Assert.Equal(2, result.Locations.Count);
            Assert.Equal(2, result.Status.PhysicalSwizzles.Count);
        }
        [Theory]
        [InlineData("return @HEIGHTFOG;")]
        [InlineData("SNOW(input) return @HEIGHTFOG;")]
        public void HeightFogIsAnOriginalUniformIncludingAfterStatementEffects(string body)
        {
            var result = Query("#define WRAP(n,p) float n(p)\n#define SNOW(p) Apply(p);\nuniform int HEIGHTFOG;WRAP(f,float input){" + body + "}");
            Assert.Equal("PotentialPhysicalGlobal", result.Status.Outcome);
            Assert.Equal("uniform int HEIGHTFOG;", Assert.Single(result.Status.Candidates).Signature);
        }
        [Fact]
        public void BareOriginExhaustionClearsDerivedEvidence()
        {
            const string text = "#define WRAP(n,p) float4 n(p)\n#define SNOW(p) Apply(p);\nWRAP(f,float4 color){SNOW(color) return color.@rgb;}";
            var full = Query(text); Assert.Single(full.Locations);
            var limited = Query(text, full.Status.Counters.Work - 1);
            Assert.Equal("ResourceLimit", limited.Status.Outcome);
            Assert.Empty(limited.Locations); Assert.Empty(limited.Status.PhysicalSwizzles);
            Assert.Empty(limited.Status.StatementEffects); Assert.Empty(limited.Status.MacroHeads);
        }
        [Theory]
        [InlineData("float HEIGHTFOG;")]
        [InlineData("\n#if A\nfloat HEIGHTFOG;\n#endif\n")]
        public void LaterOrConditionalTailShadowPreventsUniformFallback(string shadow)
        {
            var result = Query("#define WRAP(n,p) float n(p)\n#define SNOW(p) Apply(p);\nuniform int HEIGHTFOG;WRAP(f,float input){SNOW(input) return @HEIGHTFOG;" + shadow + "}");
            Assert.Empty(result.Locations);
        }
        [Fact]
        public void MalformedSameLinePrefixCannotSupplyWrapperBoundary()
        {
            var result = Query("#define WRAP(n,p) float n(p)\nBROKEN + CBUFFER_END\nWRAP(f,float input){return @input;}");
            Assert.Empty(result.Locations);
        }
        private const string BufferHeads = "#define CBUFFER_START(name) cbuffer name {\n#define CBUFFER_END };\n";
        [Theory]
        [InlineData("#define CBUFFER_START(name) cbuffer name {\n#define CBUFFER_END };\n")]
        [InlineData("#define CBUFFER_START(name)\n#define CBUFFER_END\n")]
        public void ObservedBufferShapeKeepsOriginalOrdinaryFieldsAcrossOpaqueLine(string heads)
        {
            var result = Query(heads + "#define WRAP(n,p) float n(p)\nCBUFFER_START(UnityPerMaterial)\nfloat4 color;\nGLOBALSNOWPARAMS\nfloat value;\nCBUFFER_END\nWRAP(f,float input){return @value;}");
            Assert.Equal("float value;", Assert.Single(result.Status.Candidates).Signature);
            Assert.Contains(result.Status.Gaps, g => g.Kind == "OpaquePhysicalBufferContent");
            Assert.Contains(result.Status.Gaps, g => g.Kind == "ObservedPhysicalBufferEnvelope");
        }
        [Theory]
        [InlineData("CBUFFER_START(B)\nfloat value;\n")]
        [InlineData("CBUFFER_START(B)\nCBUFFER_START(C)\nfloat value;\nCBUFFER_END\nCBUFFER_END\n")]
        [InlineData("CBUFFER_START(B)\n#if A\nfloat value;\n#endif\nCBUFFER_END\n")]
        [InlineData("CBUFFER_START(B)\nBROKEN float value;\nCBUFFER_END\n")]
        public void UncertainBufferBoundariesAndUnknownHeadersCannotSupplyFields(string body)
        { Assert.Empty(Query(BufferHeads + body + "float f(){return @value;}").Locations); }
        [Fact]
        public void IncompatibleObservedBufferReplacementVetoesEnvelope()
        { Assert.Empty(Query(BufferHeads + "#define CBUFFER_START(n) generated(n)\nCBUFFER_START(B)\nfloat value;\nCBUFFER_END\nfloat f(){return @value;}").Locations); }
        [Fact]
        public void BufferFallbackDoesNotOverrideUnknownLocalShadow()
        { Assert.Empty(Query(BufferHeads + "CBUFFER_START(B)\nfloat value;\nCBUFFER_END\nfloat f(){BROKEN(x) NEXT(x);return @value;}").Locations); }
        [Fact]
        public void LiteralStatementMacroNameNavigatesEvenAtOpaqueSuffixBarrier()
        {
            var result = Query("#define WRAP(n,p) float n(p)\n#define GLOBALSNOWLOW(data) apply(data);\nWRAP(f,float input){float color=input;@GLOBALSNOWLOW(color)\nNEXT(color);return color;}");
            Assert.Equal("Macro", Assert.Single(result.Status.Candidates).Kind);
        }
        [Theory]
        [InlineData("CBUFFER_START(Outer)\nfloat padding;\nCBUFFER_START(Inner)\nfloat value;\nCBUFFER_END\nCBUFFER_END\n")]
        [InlineData("CBUFFER_START(B)\n(\nfloat value;\nCBUFFER_END\n")]
        [InlineData("CBUFFER_START(B)\nfloat value;\nCBUFFER_END(extra)\n")]
        [InlineData("CBUFFER_START(B)\nfloat value;\nCBUFFER_END\n(extra)\n")]
        [InlineData("CBUFFER_START(B)\nfloat value;\nCBUFFER_END\n/* comment */ (extra)\n")]
        [InlineData("CBUFFER_START(B)\n;\nfloat value;\nCBUFFER_END\n")]
        public void MalformedOrNestedEnvelopeNeverRecoversInnerFields(string body)
        { Assert.Empty(Query(BufferHeads + "#define WRAP(n,p) float n(p)\n" + body + "WRAP(f,float input){return @value;}").Locations); }
        [Fact]
        public void BareBufferEndAllowsFollowingOrdinaryDeclaration()
        {
            var result = Query(BufferHeads + "#define WRAP(n,p) float n(p)\nCBUFFER_START(B)\nfloat value;\nCBUFFER_END\n/* comment */ float other;\nWRAP(f,float input){return @value;}");
            Assert.Equal("float value;", Assert.Single(result.Status.Candidates).Signature);
        }
        [Theory]
        [InlineData("#define /* alternate */ CBUFFER_START(n) generated(n)\n")]
        [InlineData("#define CBUFFER_START (name) cbuffer name {\n")]
        [InlineData("#define /* alternate */ CBUFFER_END(x)\n")]
        public void EveryCommentPrefixedOrObjectlikeIncompatibleHeadVetoes(string extra)
        { Assert.Empty(Query(BufferHeads + extra + "#define WRAP(n,p) float n(p)\nCBUFFER_START(B)\nfloat value;\nCBUFFER_END\nWRAP(f,float input){return @value;}").Locations); }
        [Fact]
        public void OversizedRecognizedBufferDefinitionCannotBeIgnored()
        { Assert.Empty(Query(BufferHeads + "#define CBUFFER_START(n) " + new string(' ', 4100) + "generated(n)\n#define WRAP(n,p) float n(p)\nCBUFFER_START(B)\nfloat value;\nCBUFFER_END\nWRAP(f,float input){return @value;}").Locations); }
        [Fact]
        public void LongCommentMacroPrefixConsumesSharedWorkBudgetAtomically()
        {
            var result = Query("#define /*" + new string('x', 20000) + "*/ other 1\nfloat value;float f(){return @value;}", 10000);
            Assert.Equal("ResourceLimit", result.Status.Outcome); Assert.Empty(result.Locations);
        }
        [Theory]
        [InlineData("#define /* alternate */ CBUFFER_START(n) generated(n)\n")]
        [InlineData("#define CBUFFER_START (name) cbuffer name {\n")]
        public void OrdinaryFunctionCannotUseIncompatibleEnvelopeEither(string extra)
        { Assert.Empty(Query(BufferHeads + extra + "CBUFFER_START(B)\nfloat value;\nCBUFFER_END\nfloat f(){return @value;}").Locations); }
        [Fact]
        public void LongWhitespaceMacroPrefixConsumesSharedWorkBudgetAtomically()
        {
            var result = Query("#define " + new string(' ', 20000) + "other 1\nfloat value;float f(){return @value;}", 10000);
            Assert.Equal("ResourceLimit", result.Status.Outcome); Assert.Empty(result.Locations); Assert.Empty(result.Status.MacroHeads);
        }
        [Theory]
        [InlineData("float4 other, field;")]
        [InlineData("float4 field[2];")]
        [InlineData("float4 field[;")]
        [InlineData("Unknown field;")]
        public void UnsupportedRelevantAlternativeWithholdsDerivedSelection(string other)
        {
            var result = Query("#if A\nstruct S{float4 field;};\n#else\nstruct S{" + other + "};\n#endif\nfloat f(S receiver){return receiver.field.@xy;}");
            Assert.Empty(result.Status.PhysicalSwizzles); Assert.Empty(result.Locations);
        }
        public void Dispose() { Directory.Delete(root, true); }
    }
}
