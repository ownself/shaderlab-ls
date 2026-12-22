using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Text;
using ShaderLab.Preprocessing;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class SignatureHelpProviderTests
    {
        [Theory]
        [InlineData("f(v)", "Texture2D<float4> a", "Texture2D<float4> a")]
        [InlineData("f(v,)", "in Texture2D<float4> a, SamplerState b", "in Texture2D<float4> a")]
        [InlineData("f(v,)", "Texture2D<float4>, SamplerState", "Texture2D<float4>")]
        public void ResourceCompleteAndPrefixLabelsRetainExplicitElement(string call, string parameters, string label)
        {
            string text = "float f(" + parameters + "); Texture2D<float4> v; float use(){return " + call + ";}";
            var analysis = Analyze(text);
            int offset = text.LastIndexOf(call, StringComparison.Ordinal) + (call.Contains(',') ? call.Length - 1 : 2);
            var help = SignatureHelpProvider.Build(analysis, offset);
            Assert.NotNull(help);
            Assert.Equal(label, Assert.Single(help!.Signatures).Parameters[0].Label);
            Assert.All(analysis.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
        }
        [Theory]
        [InlineData("Texture2D v;")]
        [InlineData("Texture2D<float3> v;")]
        [InlineData("SamplerState v;")]
        [InlineData("const Texture2D<float4> v;")]
        public void ResourceUnknownOrMismatchingPrefixDoesNotPublish(string declaration)
        {
            string text = "float f(Texture2D<float4> a, SamplerState b); " + declaration + " float use(){return f(v,);}";
            Assert.Null(SignatureHelpProvider.Build(Analyze(text), text.LastIndexOf("v,", StringComparison.Ordinal) + 2));
        }
        [Theory]
        [InlineData("f(v)", "float a[2]", "float[2] a")]
        [InlineData("f(v,)", "in float a[2], int b", "in float[2] a")]
        [InlineData("f(v,)", "float [2], int", "float[2]")]
        public void FixedArrayCompleteAndPrefixLabelsRetainDimensions(string call, string parameters, string label)
        {
            string text = "float f(" + parameters + "); float v[2]; float use(){return " + call + ";}";
            var analysis = Analyze(text);
            int offset = text.LastIndexOf(call, StringComparison.Ordinal) + (call.Contains(',') ? call.Length - 1 : 2);
            var help = SignatureHelpProvider.Build(analysis, offset);
            Assert.NotNull(help);
            Assert.Equal(label, Assert.Single(help!.Signatures).Parameters[0].Label);
            Assert.All(analysis.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
        }
        [Theory]
        [InlineData("float v[];")]
        [InlineData("float<int> v[2];")]
        [InlineData("float v[3];")]
        public void FixedArrayUnknownOrMismatchingPrefixDoesNotPublish(string declaration)
        {
            string text = "float f(float a[2], int b); " + declaration + " float use(){return f(v,);}";
            Assert.Null(SignatureHelpProvider.Build(Analyze(text), text.LastIndexOf("v,", StringComparison.Ordinal) + 2));
        }
        [Theory]
        [InlineData("#define F f", "F(normalize(v))")]
        [InlineData("#define F(x) f(x)", "F(normalize(v))")]
        public void NormalizeContainingMacroCallHasNoSignaturePresentation(string macro, string expression)
        {
            string text = "float f(float3 x); float3 v;\n" + macro + "\nfloat use(){return " + expression + ";}";
            var analysis = Analyze(text);
            Assert.Null(SignatureHelpProvider.Build(analysis, text.LastIndexOf("normalize(v)", StringComparison.Ordinal)));
            Assert.All(analysis.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
        }
        [Fact]
        public void NormalizeNestedResultPublishesOnlyOuterSourceSignature()
        {
            string text = "float f(float3 x); float f(int3 x); float3 v; float use(){return f(normalize(v));}";
            var analysis = Analyze(text);
            var help = SignatureHelpProvider.Build(analysis, text.LastIndexOf("normalize(v)", StringComparison.Ordinal))!;
            Assert.NotNull(help);
            Assert.Single(help.Signatures);
            Assert.Contains("f(float3 x)", help.Signatures[0].Label);
            Assert.Null(SignatureHelpProvider.Build(analysis, text.LastIndexOf("normalize(v)", StringComparison.Ordinal) + 10));
            Assert.All(analysis.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
        }
        private static DocumentAnalysis Analyze(string text, bool shader = false)
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), shader ? "signature-provider.shader" : "signature-provider.hlsl")).AbsoluteUri;
            var store = new DocumentStore(); store.Open(uri, shader ? "shaderlab" : "hlsl", text, 1);
            var analysis = new DocumentAnalysis(store.Get(uri)!);
            EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(Path.GetTempPath()), CancellationToken.None);
            return analysis;
        }
        [Theory]
        [InlineData("float<int> x; float use(){return f(x+1);}")]
        [InlineData("float use(float<int> x){return f(x+1);}")]
        [InlineData("float<int> first,x; float use(){return f(x+1);}")]
        [InlineData("float use(){float<int> first,x; return f(x+1);}")]
        [InlineData("float2<int> v; float use(){return f(v.x+1);}")]
        [InlineData("float use(float2<int> v){return f(v.x+1);}")]
        [InlineData("float2<int> first,v; float use(){return f(v.x+1);}")]
        [InlineData("float use(){float2<int> first,v; return f(v.x+1);}")]
        public void ArithmeticGenericOperandSyntaxSuppressesCompleteSignatures(string body)
        {
            string text = "float f(float a); " + body;
            var analysis = Analyze(text);
            Assert.Null(SignatureHelpProvider.Build(analysis, text.LastIndexOf("+1", StringComparison.Ordinal)));
            Assert.All(analysis.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
        }
        [Theory]
        [InlineData("float", "x")]
        [InlineData("float2", "x.r")]
        public void ArithmeticConditionalGenericOperandVetoesAllSignatures(string type, string argument)
        {
            string text = "float f(float a);\n#if defined(FEATURE)\n" + type + " x;\n#else\n" + type + "<int> first,x;\n#endif\nfloat use(){return f(" + argument + "+1);}";
            var analysis = Analyze(text);
            Assert.Null(SignatureHelpProvider.Build(analysis, text.LastIndexOf("+1", StringComparison.Ordinal)));
            Assert.All(analysis.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
        }
        [Theory]
        [InlineData("float use(in const float x){return f(x+1);}")]
        [InlineData("static const float first,x; float use(){return f(x+1);}")]
        [InlineData("float use(in const float2 v){return f(v.r+1);}")]
        [InlineData("static const float2 first,v; float use(){return f(v.r+1);}")]
        public void ArithmeticPlainModifiedSlotsStillPublishCompleteSignatures(string body)
        {
            string text = "float f(float a); " + body;
            var help = SignatureHelpProvider.Build(Analyze(text), text.LastIndexOf("+1", StringComparison.Ordinal));
            Assert.NotNull(help); Assert.Single(help!.Signatures);
        }
        [Fact]
        public void ArithmeticCompleteSignaturesRetainBothScalarCandidatesButNeverExpandPrefixesOrNestedArguments()
        {
            string text = "float f(int x); float f(float x); float use(){return f(1+2);}";
            var analysis = Analyze(text);
            var help = SignatureHelpProvider.Build(analysis, text.LastIndexOf("1+2", StringComparison.Ordinal) + 1)!;
            Assert.NotNull(help); Assert.Equal(2, help.Signatures.Count); Assert.Null(help.ActiveSignature);
            Assert.Contains(help.Signatures, s => s.Parameters[0].Label == "int x");
            Assert.Contains(help.Signatures, s => s.Parameters[0].Label == "float x");
            Assert.All(analysis.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
            foreach (string expression in new[] { "1+2,", "g(1+2)" })
            {
                string unknown = "float f(float x,int y); int g(int x); float use(){return f(" + expression + ");}";
                Assert.Null(SignatureHelpProvider.Build(Analyze(unknown), unknown.LastIndexOf(expression, StringComparison.Ordinal) + expression.Length));
            }
        }
        [Fact]
        public void ScalarConvertedDecoyRemainsSignatureCandidate()
        {
            string text = "float f(float x,int y); int f(int x,float y); float f(float x,float y); int x; float y; float use(){return f(x,y);}";
            var help = SignatureHelpProvider.Build(Analyze(text), text.LastIndexOf(',') + 1)!;
            Assert.NotNull(help); Assert.Equal(2, help.Signatures.Count); Assert.Null(help.ActiveSignature);
            Assert.Contains(help.Signatures, s => s.Parameters.All(p => p.Label.StartsWith("float ", StringComparison.Ordinal)));
            Assert.Contains(help.Signatures, s => s.Parameters[0].Label == "int x");
        }
        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void ScalarCompleteAndPrefixConversionRetainsEveryCandidateWithoutRanking(bool incomplete, bool reverse)
        {
            string declarations = reverse ? "int f(int x,int y); float f(in float x,int y);" : "float f(in float x,int y); int f(int x,int y);";
            string text = declarations + " float use(){return f(1," + (incomplete ? "" : "2") + ");}";
            var analysis = Analyze(text);
            var help = SignatureHelpProvider.Build(analysis, text.LastIndexOf(',') + 1)!;
            Assert.NotNull(help); Assert.Equal(2, help.Signatures.Count); Assert.Null(help.ActiveSignature);
            Assert.Contains(help.Signatures, s => s.Parameters[0].Label == "int x");
            Assert.Contains(help.Signatures, s => s.Parameters[0].Label == "in float x");
            Assert.All(help.Signatures, s => Assert.Contains("scalar int-to-float input conversion", s.Documentation));
            string converted = "float f(float x,int y); float use(){return f(1," + (incomplete ? "" : "2") + ");}";
            var single = SignatureHelpProvider.Build(Analyze(converted), converted.LastIndexOf(',') + 1)!;
            Assert.Single(single.Signatures); Assert.Null(single.ActiveSignature);
            foreach (string direction in new[] { "out", "inout" })
            {
                string unknown = "float f(" + direction + " float x,int y); float use(){return f(1," + (incomplete ? "" : "2") + ");}";
                Assert.Null(SignatureHelpProvider.Build(Analyze(unknown), unknown.LastIndexOf(',') + 1));
            }
            Assert.All(analysis.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
        }
        [Theory]
        [InlineData("", 0, false)]
        [InlineData("", 1, false)]
        [InlineData("1", 1, false)]
        [InlineData("1.0", 1, true)]
        public void BalancedEmptySlotsAreEditingCandidates(string prefix, int slot, bool shader)
        {
            string text = "float f(int a,int b); float f(int c,int d,int e); float f(float a,int b); float f(int shortOnly); float use(){return f(" + prefix + " /*p*/, /*q*/);}";
            if (shader) { text = "Shader \"T\" { SubShader { Pass {\nHLSLPROGRAM\n" + text + "\nENDHLSL\n} } }"; }
            var a = Analyze(text, shader); var route = Assert.Single(a.RoutedEntries);
            var before = route.CompatibilityAttempted;
            int comma = text.LastIndexOf(", /*q*/", StringComparison.Ordinal);
            int offset = slot == 0 ? text.LastIndexOf("f(", StringComparison.Ordinal) + 2 : comma + 1;
            var help = SignatureHelpProvider.Build(a, offset)!;
            Assert.NotNull(help); Assert.Equal(prefix == "1.0" ? 1 : 3, help.Signatures.Count);
            Assert.Equal(slot, help.ActiveParameter); Assert.Null(help.ActiveSignature);
            Assert.All(help.Signatures, x => Assert.Contains("empty slots are not applicability evidence", x.Documentation));
            Assert.Equal(before, route.CompatibilityAttempted);
            Assert.Equal(prefix == "" ? GuardedAnalysisStatus.Unsupported : GuardedAnalysisStatus.Accepted, route.Analysis.Status);
            if (prefix == "") { Assert.Empty(route.Analysis.Regions); Assert.Single(route.Analysis.IncompleteSignature!.Region.Composition.Semantics.Parse.Diagnostics); }
        }
        [Theory]
        [InlineData("missing,")]
        [InlineData("1+2,")]
        [InlineData("true,")]
        [InlineData("1,;")]
        [InlineData(";")]
        [InlineData("outer(f(,),2)")]
        public void IncompleteUnknownAndUnbalancedRemainUnpublished(string body)
        {
            string text = "float f(int a,int b); float use(){return f(" + body + ");}";
            var a = Analyze(text);
            Assert.Null(SignatureHelpProvider.Build(a, text.LastIndexOf(',', text.Length - 1) + 1));
        }
        [Fact]
        public void IncompleteConditionalAndSharedConsumersKeepIdentities()
        {
            string text = "#if defined(FEATURE)\nfloat f(int a,int b);\n#else\nint f(int a,int b);\n#endif\nfloat use(){return f(,);}";
            var a = Analyze(text); int offset = text.LastIndexOf(',') + 1;
            var help = SignatureHelpProvider.Build(a, offset)!;
            Assert.NotNull(help); Assert.Equal(2, help.Signatures.Count);
            Assert.NotEqual(help.Signatures[0].Documentation, help.Signatures[1].Documentation);
            string shared = "Shader \"T\" {\nHLSLINCLUDE\nfloat f(int a,int b); float use(){return f(1,);}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
            var consumers = Analyze(shared, true); offset = shared.IndexOf("1,", StringComparison.Ordinal) + 2;
            Assert.Equal(2, SignatureHelpProvider.Build(consumers, offset)!.Signatures.Count);
            Assert.Null(SignatureHelpProvider.Build(Analyze(shared.Replace("float b;", "float b = ;", StringComparison.Ordinal), true), offset));
        }
        [Theory]
        [InlineData("#define F f\nfloat f(int a,int b); float use(){return F(,);}")]
        [InlineData("#define X 1\nfloat f(int a,int b); float use(){return f(X,);}")]
        [InlineData("float f(int a,int b); float use(){f(,); return f(,);}")]
        [InlineData("float f(int a,int b); float use(){float x = ; return f(,);}")]
        [InlineData("float f(int a,int b); float use(){int f; return f(,);}")]
        [InlineData("float f(int a,int b){return f(,);}")]
        [InlineData("float f(int a,int b); float use(){bool x; return f(x,);}")]
        public void IncompleteRecoveryFailsClosed(string text)
        {
            var a = Analyze(text); Assert.Null(SignatureHelpProvider.Build(a, text.LastIndexOf(',') + 1));
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void VectorCompleteAndBalancedPrefixShareExactRuleWithoutRanking(bool incomplete)
        {
            string text = "float f(float2 a,int b); int f(in float2 other,int b); float f(int3 a,int b); float2 v; float use(){return f(v," + (incomplete ? "" : "1") + ");}";
            var a = Analyze(text); int offset = text.LastIndexOf(',') + 1;
            var measured = new GuardedCallBudget(CancellationToken.None);
            var help = SignatureHelpProvider.Build(a, offset, CancellationToken.None, measured)!;
            Assert.NotNull(help); Assert.Equal(2, help.Signatures.Count);
            Assert.Null(help.ActiveSignature); Assert.Equal(1, help.ActiveParameter);
            Assert.All(help.Signatures, s =>
            {
                Assert.Contains("float2", s.Parameters[0].Label);
                Assert.Contains("Supported exact identities and scalar int-to-float input conversion", s.Documentation);
                Assert.Contains("No best-overload ranking; other conversions are not modeled", s.Documentation);
            });
            Assert.NotEqual(help.Signatures[0].Documentation, help.Signatures[1].Documentation);
            if (incomplete) { Assert.All(help.Signatures, s => Assert.Contains("empty slots are not applicability evidence", s.Documentation)); }
            Assert.Throws<GuardedQueryBudgetException>(() => SignatureHelpProvider.Build(a, offset, CancellationToken.None, new GuardedCallBudget(CancellationToken.None, measured.Work - 1)));
            Assert.Throws<GuardedQueryBudgetException>(() => SignatureHelpProvider.Build(a, offset, CancellationToken.None, new GuardedCallBudget(CancellationToken.None, candidateLimit: 1)));
            using var cancel = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => SignatureHelpProvider.Build(a, offset, cancel.Token, new GuardedCallBudget(cancel.Token, checkpoint: work => { if (work == measured.Work - 1) { cancel.Cancel(); } })));
            Assert.All(a.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MatrixCompleteAndBalancedPrefixShareExactRuleWithoutRanking(bool incomplete)
        {
            string text = "float f(float2x3 a,int b); int f(in float2x3 other,int b); float f(float3x2 a,int b); float2x3 v; float use(){return f(v," + (incomplete ? "" : "1") + ");}";
            var a = Analyze(text); int offset = text.LastIndexOf(',') + 1;
            var measured = new GuardedCallBudget(CancellationToken.None);
            var help = SignatureHelpProvider.Build(a, offset, CancellationToken.None, measured)!;
            Assert.NotNull(help); Assert.Equal(2, help.Signatures.Count);
            Assert.Null(help.ActiveSignature); Assert.Equal(1, help.ActiveParameter);
            Assert.All(help.Signatures, s =>
            {
                Assert.Contains("float2x3", s.Parameters[0].Label);
                Assert.Contains("Supported exact identities and scalar int-to-float input conversion", s.Documentation);
                Assert.Contains("No best-overload ranking; other conversions are not modeled", s.Documentation);
            });
            Assert.NotEqual(help.Signatures[0].Documentation, help.Signatures[1].Documentation);
            if (incomplete) { Assert.All(help.Signatures, s => Assert.Contains("empty slots are not applicability evidence", s.Documentation)); }
            Assert.Throws<GuardedQueryBudgetException>(() => SignatureHelpProvider.Build(a, offset, CancellationToken.None, new GuardedCallBudget(CancellationToken.None, measured.Work - 1)));
            Assert.Throws<GuardedQueryBudgetException>(() => SignatureHelpProvider.Build(a, offset, CancellationToken.None, new GuardedCallBudget(CancellationToken.None, candidateLimit: 1)));
            using var cancel = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => SignatureHelpProvider.Build(a, offset, cancel.Token, new GuardedCallBudget(cancel.Token, checkpoint: work => { if (work == measured.Work - 1) { cancel.Cancel(); } })));
            Assert.All(a.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
        }
        [Fact]
        public void SwizzleCompleteCandidatesDoNotExpandBalancedPrefixAllowlist()
        {
            string declarations = "float f(float2 a,int b); int f(in float2 a,int b); float f(int2 a,int b); float3 v; ";
            string complete = declarations + "float use(){return f(v.yx,1);}";
            var analysis = Analyze(complete);
            var help = SignatureHelpProvider.Build(analysis, complete.LastIndexOf(',') + 1)!;
            Assert.NotNull(help); Assert.Equal(2, help.Signatures.Count);
            Assert.Null(help.ActiveSignature); Assert.Equal(1, help.ActiveParameter);
            Assert.All(help.Signatures, s => Assert.Contains("float2", s.Parameters[0].Label));
            string incomplete = declarations + "float use(){return f(v.yx,);}";
            Assert.Null(SignatureHelpProvider.Build(Analyze(incomplete), incomplete.LastIndexOf(',') + 1));
            foreach (string prefix in new[] { "v", "" })
            {
                string control = "float f(float3 a,int b); float3 v; float use(){return f(" + prefix + ",);}";
                Assert.Single(SignatureHelpProvider.Build(Analyze(control), control.LastIndexOf(',') + 1)!.Signatures);
            }
            Assert.All(analysis.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
        }
        [Fact]
        public void StructureCompleteSignatureDoesNotEnableIncompleteStructurePrefix()
        {
            string declarations = "struct S {float x;}; float f(S a,int b); S v; ";
            string complete = declarations + "float use(){return f(v,1);}";
            var analysis = Analyze(complete);
            Assert.Single(SignatureHelpProvider.Build(analysis, complete.LastIndexOf(',') + 1)!.Signatures);
            string prefix = declarations + "float use(){return f(v,);}";
            var incomplete = Analyze(prefix);
            Assert.Null(SignatureHelpProvider.Build(incomplete, prefix.LastIndexOf(',') + 1));
            Assert.All(analysis.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
            Assert.All(incomplete.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
        }
        [Theory]
        [InlineData("out", "float2")]
        [InlineData("inout", "int3")]
        [InlineData("", "bool2")]
        public void VectorUnknownSuppressesCompleteAndPrefixCandidates(string modifier, string argumentType)
        {
            foreach (bool incomplete in new[] { false, true })
            {
                string text = "float f(float2 a,int b); float f(" + modifier + " float2 a,int b); " + argumentType + " v; float use(){return f(v," + (incomplete ? "" : "1") + ");}";
                var a = Analyze(text);
                Assert.Null(SignatureHelpProvider.Build(a, text.LastIndexOf(',') + 1));
                Assert.All(a.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
            }
        }
        [Theory]
        [InlineData("out", "float2x3")]
        [InlineData("inout", "float3x2")]
        [InlineData("", "bool2")]
        public void MatrixUnknownSuppressesCompleteAndPrefixCandidates(string modifier, string argumentType)
        {
            foreach (bool incomplete in new[] { false, true })
            {
                string text = "float f(float2x3 a,int b); float f(" + modifier + " float2x3 a,int b); " + argumentType + " v; float use(){return f(v," + (incomplete ? "" : "1") + ");}";
                var a = Analyze(text);
                Assert.Null(SignatureHelpProvider.Build(a, text.LastIndexOf(',') + 1));
                Assert.All(a.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
            }
        }
        [Fact]
        public void VectorSharedConsumersStillRequireEveryConsumer()
        {
            string text = "Shader \"T\" {\nHLSLINCLUDE\nfloat f(float2 x); float2 v; float use(){return f(v);}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
            int offset = text.IndexOf("f(v)", StringComparison.Ordinal) + 2;
            Assert.Equal(2, SignatureHelpProvider.Build(Analyze(text, true), offset)!.Signatures.Count);
            Assert.Null(SignatureHelpProvider.Build(Analyze(text.Replace("float b;", "float b = ;", StringComparison.Ordinal), true), offset));
        }
        [Fact]
        public void MatrixSharedConsumersStillRequireEveryConsumer()
        {
            string text = "Shader \"T\" {\nHLSLINCLUDE\nfloat f(float2x3 x); float2x3 v; float use(){return f(v);}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
            int offset = text.IndexOf("f(v)", StringComparison.Ordinal) + 2;
            Assert.Equal(2, SignatureHelpProvider.Build(Analyze(text, true), offset)!.Signatures.Count);
            Assert.Null(SignatureHelpProvider.Build(Analyze(text.Replace("float b;", "float b = ;", StringComparison.Ordinal), true), offset));
        }
        [Fact]
        public void IncompleteQueryIsAtomicAndRetryable()
        {
            string text = "float f(int a,int b); float f(int c,int d,int e); float use(){return f(1,);}";
            var a = Analyze(text); int offset = text.LastIndexOf(',') + 1;
            var measured = new GuardedCallBudget(CancellationToken.None);
            Assert.NotNull(SignatureHelpProvider.Build(a, offset, CancellationToken.None, measured));
            Assert.Throws<GuardedQueryBudgetException>(() => SignatureHelpProvider.Build(a, offset, CancellationToken.None, new GuardedCallBudget(CancellationToken.None, measured.Work - 1)));
            Assert.Throws<GuardedQueryBudgetException>(() => SignatureHelpProvider.Build(a, offset, CancellationToken.None, new GuardedCallBudget(CancellationToken.None, candidateLimit: 1)));
            using var cancel = new CancellationTokenSource();
            var budget = new GuardedCallBudget(cancel.Token, checkpoint: work => { if (work == measured.Work - 1) { cancel.Cancel(); } });
            Assert.Throws<OperationCanceledException>(() => SignatureHelpProvider.Build(a, offset, cancel.Token, budget));
            Assert.NotNull(SignatureHelpProvider.Build(a, offset));
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CompleteOrdinaryOverloadsAreNotRanked(bool shader)
        {
            string text = "float f(int x); int f(int other); float use(){return f(1);}";
            if (shader) { text = "Shader \"T\" { SubShader { Pass {\nHLSLPROGRAM\n" + text + "\nENDHLSL\n} } }"; }
            var a = Analyze(text, shader); int offset = text.LastIndexOf("f(1", StringComparison.Ordinal) + 2;
            var help = SignatureHelpProvider.Build(a, offset)!;
            Assert.NotNull(help); Assert.Equal(2, help.Signatures.Count); Assert.Null(help.ActiveSignature); Assert.Equal(0, help.ActiveParameter);
            Assert.All(help.Signatures, s => { Assert.Contains("candidate; overload/variant not selected", s.Label); Assert.Contains(a.Document.Uri + "@", s.Documentation); Assert.Single(s.Parameters); });
            Assert.NotEqual(help.Signatures[0].Documentation, help.Signatures[1].Documentation);
            Assert.All(a.RoutedEntries, e => Assert.False(e.CompatibilityAttempted));
        }
        [Theory]
        [InlineData("float f(int x); float use(){return f(1.0);}", "NoMatch")]
        [InlineData("float f(int x); float use(){return f(1%2);}", "Unknown")]
        [InlineData("float f(int x); float use(){return f(missing);}", "Unknown")]
        public void UnknownIsNotKnownMismatch(string text, string state)
        {
            var a = Analyze(text); int offset = text.LastIndexOf("f(", StringComparison.Ordinal) + 2;
            var query = SignatureCandidates.Query(Assert.Single(a.RoutedEntries), a.Document.Uri, a.Source, offset, new GuardedCallBudget(CancellationToken.None), CancellationToken.None);
            Assert.Equal(state, query.State.ToString()); Assert.Null(SignatureHelpProvider.Build(a, offset));
        }
        [Fact]
        public void ConditionalIdentitiesAndNestedCursorArePreserved()
        {
            string text = "#if defined(FEATURE)\nfloat f(int x);\n#else\nint f(int x);\n#endif\nfloat outer(float x,int y); float use(){return outer(f(1),2);}";
            var a = Analyze(text); int offset = text.LastIndexOf("f(1", StringComparison.Ordinal) + 2;
            var help = SignatureHelpProvider.Build(a, offset)!; Assert.Equal(2, help.Signatures.Count);
            Assert.All(help.Signatures, s => Assert.Contains(" f(", s.Label)); Assert.Null(help.ActiveSignature);
        }
        [Fact]
        public void ExactScalarFloatAndZeroArityIndices()
        {
            string text = "float f(float x); float f(int x); float z(); float use(){return f(1.0)+z();}";
            var a = Analyze(text);
            var help = SignatureHelpProvider.Build(a, text.LastIndexOf("f(1", StringComparison.Ordinal) + 2)!;
            Assert.Single(help.Signatures); Assert.Equal("float x", help.Signatures[0].Parameters[0].Label);
            Assert.Null(SignatureHelpProvider.Build(a, text.LastIndexOf("z()", StringComparison.Ordinal) + 2)!.ActiveParameter);
        }
        [Fact]
        public void MacroAnchorsAndUnsupportedInnerCallsDoNotFallback()
        {
            foreach (string text in new[] {
                "#define F f\nfloat f(int x); float use(){return F(1);}",
                "float outer(float x); float use(){return outer(obj.method(1));}" })
            {
                var a = Analyze(text); int offset = text.LastIndexOf("(1", StringComparison.Ordinal) + 1;
                Assert.Null(SignatureHelpProvider.Build(a, offset));
            }
        }
        [Fact]
        public void SharedActualConsumersAreAllGated()
        {
            string shared = "Shader \"T\" {\nHLSLINCLUDE\nfloat f(int x); float use(){return f(1);}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
            var a = Analyze(shared, true); int offset = shared.IndexOf("f(1", StringComparison.Ordinal) + 2;
            var help = SignatureHelpProvider.Build(a, offset)!; Assert.Equal(2, help.Signatures.Count);
            Assert.NotEqual(help.Signatures[0].Documentation, help.Signatures[1].Documentation);
            var broken = Analyze(shared.Replace("float b;", "float b = ;", StringComparison.Ordinal), true);
            Assert.Null(SignatureHelpProvider.Build(broken, offset));
        }
        [Fact]
        public void QueryBudgetAndCancellationDoNotPublishPrefixes()
        {
            string text = "float f(int x); float f(int y); float use(){return f(1);}";
            var a = Analyze(text); int offset = text.LastIndexOf("f(1", StringComparison.Ordinal) + 2;
            var measured = new GuardedCallBudget(CancellationToken.None);
            Assert.NotNull(SignatureHelpProvider.Build(a, offset, CancellationToken.None, measured));
            Assert.Throws<GuardedQueryBudgetException>(() => SignatureHelpProvider.Build(a, offset, CancellationToken.None, new GuardedCallBudget(CancellationToken.None, measured.Work - 1)));
            Assert.Throws<GuardedQueryBudgetException>(() => SignatureHelpProvider.Build(a, offset, CancellationToken.None, new GuardedCallBudget(CancellationToken.None, candidateLimit: 1)));
            using var cancel = new CancellationTokenSource();
            var budget = new GuardedCallBudget(cancel.Token, checkpoint: work => { if (work == measured.Work - 1) { cancel.Cancel(); } });
            Assert.Throws<OperationCanceledException>(() => SignatureHelpProvider.Build(a, offset, cancel.Token, budget));
            Assert.NotNull(SignatureHelpProvider.Build(a, offset));
        }
        [Fact]
        public void ConcreteDtoSourceGenerationEmitsZeroAndOmitsNull()
        {
            var help = new SignatureHelpResult { ActiveParameter = 0 };
            help.Signatures.Add(new SignatureInformation { Label = "candidate", Parameters = { new ParameterInformation { Label = "int x" } } });
            Assert.Equal("{\"signatures\":[{\"label\":\"candidate\",\"parameters\":[{\"label\":\"int x\"}]}],\"activeParameter\":0}", JsonSerializer.Serialize(help, LanguageJsonContext.Default.SignatureHelpResult));
            help.ActiveSignature = 0;
            Assert.Contains("\"activeSignature\":0", JsonSerializer.Serialize(help, LanguageJsonContext.Default.SignatureHelpResult));
            Assert.Equal("null", JsonSerializer.Serialize((SignatureHelpResult?)null, LanguageJsonContext.Default.SignatureHelpResult));
        }
    }
}
