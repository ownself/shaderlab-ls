using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Syntax;
using ShaderLab.Syntax.Hlsl;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class HlslParserTests
    {
        [Theory]
        [InlineData("0")]
        [InlineData("0.5")]
        [InlineData("0x10")]
        public void LiteralNamedCastIsSyntaxWithoutTypeCertification(string literal)
        {
            var parse = Check("float f(){return (UnknownWrittenType)" + literal + ";}");
            Assert.Empty(parse.Diagnostics);
            Assert.Contains(CastNodes(parse.Root), n => n.Kind == HlslNodeKind.CastExpression);
        }
        [Theory]
        [InlineData("(foo)+x")]
        [InlineData("(foo)-x")]
        [InlineData("(foo)(x)")]
        [InlineData("(foo).x")]
        [InlineData("(foo)[0]")]
        public void AmbiguousNamedExpressionsRemainExpressions(string expression)
        {
            var parse = Check("float f(){return " + expression + ";}");
            Assert.DoesNotContain(CastNodes(parse.Root), n => n.Kind == HlslNodeKind.CastExpression);
        }
        private static IEnumerable<HlslNode> CastNodes(HlslNode root)
        {
            var pending = new Stack<HlslNode>(); pending.Push(root);
            while (pending.Count != 0)
            {
                var node = pending.Pop(); yield return node;
                foreach (var child in node.Elements.OfType<HlslNode>()) { pending.Push(child); }
            }
        }
        [Fact]
        public void MissingMemberClassificationPreservesOriginalDiagnosticAndTokens()
        {
            foreach (string statement in new[] { "return input.;", "input.;" })
            {
                string text = "float f(S input){" + statement + "} float after;";
                var parse = Check(text); var member = MissingMemberRecovery.Find(parse, CancellationToken.None);
                Assert.NotNull(member); var missing = Assert.IsType<HlslToken>(member.Elements[2]);
                Assert.True(missing.IsMissing); Assert.Equal(0, missing.Span.Length);
                Assert.Equal(text.IndexOf(".;", StringComparison.Ordinal) + 1, missing.Span.Start);
                var diagnostic = Assert.Single(parse.Diagnostics); Assert.Equal(1, diagnostic.Span.Length);
                Assert.Equal(missing.Span.Start, diagnostic.Span.Start); Assert.Contains(parse.Lex.Tokens, t => t.Text == "after");
            }
            foreach (string statement in new[] { "return input.", "return if.;}", "return make().;}", "return input. + 1;}", "return (input).;}", "return items[0].;}", "return input.field.;}", "return use(input.);}", "float x = input.;}", "input.; input.;}", "return input.;" })
            {
                var parse = Check("float f(S input){" + statement);
                Assert.Null(MissingMemberRecovery.Find(parse, CancellationToken.None));
            }
        }
        [Fact]
        public void MissingMemberClassificationBoundsWideTreesAndHonorsCancellation()
        {
            string text = string.Concat(Enumerable.Repeat("float a;", 100001)) + "float f(S input){return input.;}";
            var parse = Check(text, timeoutSeconds: 30); Assert.Single(parse.Diagnostics);
            Assert.Throws<GuardedQueryBudgetException>(() => MissingMemberRecovery.Find(parse, CancellationToken.None));
            Assert.Throws<OperationCanceledException>(() => MissingMemberRecovery.Find(parse, new CancellationToken(true)));
        }
        [Fact]
        public void ParsesDeclarationsTypesParametersAndAnnotations()
        {
            HlslParseResult result = Check("struct Input { float3 pos : POSITION; float2 uv : TEXCOORD0; };\ncbuffer Settings : register(b0) { float4 tint; row_major float4x4 matrix; };\nTexture2D<float4> tex : register(t0); SamplerState samp;\nstatic const float weights[2] = {1,2};\n[earlydepthstencil] float4 frag(in Input input, float scale = 1) : SV_Target { float2 uv = input.uv; return tex.Sample(samp, uv) * tint; }");
            Assert.Empty(result.Diagnostics);
            Assert.Single(Nodes(result.Root), n => n.Kind == HlslNodeKind.Struct);
            Assert.Single(Nodes(result.Root), n => n.Kind == HlslNodeKind.ConstantBuffer);
            Assert.Single(Nodes(result.Root), n => n.Kind == HlslNodeKind.Function);
            Assert.Equal(2, Nodes(result.Root).Count(n => n.Kind == HlslNodeKind.Parameter));
            Assert.Contains(Nodes(result.Root), n => n.Kind == HlslNodeKind.MemberExpression);
            Assert.Contains(Nodes(result.Root), n => n.Kind == HlslNodeKind.CallExpression);
        }

        [Theory]
        [InlineData("CBUFFER_END")]
        [InlineData("UNKNOWN_DECLARATION_MACRO")]
        public void StandaloneMacroDoesNotConsumeFollowingFunctionReturnType(string macro)
        {
            var parse = Check(macro + "\nVertexOutput VertexFunction(VertexInput v) { VertexOutput o = (VertexOutput)0; return o; }");
            var function = Assert.Single(parse.Root.Elements.OfType<HlslNode>(), n => n.Kind == HlslNodeKind.Function);
            var type = Assert.IsType<HlslNode>(function.Elements[0]);
            Assert.Equal(HlslNodeKind.Type, type.Kind);
            Assert.Equal("VertexOutput", Assert.IsType<HlslToken>(Assert.Single(type.Elements)).Text);
            Assert.DoesNotContain(parse.Diagnostics, d => d.Span.Start >= function.Span.Start && d.Span.Start < function.Span.End);
            Assert.Contains(parse.Root.Elements.OfType<HlslNode>(), n => n.Kind == HlslNodeKind.Unknown);
        }

        [Fact]
        public void ParsesCommonStatementsAndInitializers()
        {
            HlslParseResult result = Check("float f(float x) { float a = 0, b[2] = {1,2}; for(int i=0;i<2;i++) { a += b[i]; } while(x>0) x--; do { x++; } while(x<1); if(a) return x ? a : b[0]; else discard; switch(x) { case 0: break; default: continue; } ; return a; }");
            Assert.Empty(result.Diagnostics);
            foreach (HlslNodeKind kind in new[] { HlslNodeKind.ForStatement, HlslNodeKind.WhileStatement, HlslNodeKind.DoStatement, HlslNodeKind.IfStatement, HlslNodeKind.SwitchStatement, HlslNodeKind.ConditionalExpression, HlslNodeKind.IndexExpression, HlslNodeKind.AssignmentExpression })
            { Assert.Contains(Nodes(result.Root), n => n.Kind == kind); }
        }

        [Fact]
        public void HandlesBuiltinCastsNestedResourceTypesAndStatementAttributes()
        {
            HlslParseResult result = Check("Texture2D<vector<float,4>> tex; float f(float x) { [unroll(4)] for(int i=0;i<4;i++) { x += (float)i; } [branch] if(x) return (half)x; return x; }");
            Assert.Empty(result.Diagnostics);
            Assert.Equal(2, Nodes(result.Root).Count(n => n.Kind == HlslNodeKind.CastExpression));
            Assert.Equal(2, Nodes(result.Root).Count(n => n.Kind == HlslNodeKind.AttributedStatement));
        }

        [Fact]
        public void HandlesBomAndUnityControlAttributeMacros()
        {
            HlslParseResult result = Check("\uFEFFfloat f(float x) { UNITY_BRANCH\nif (x > 0) { UNITY_UNROLL for (int i = 0; i < 4; i++) { x += i; } } UNITY_FLATTEN if (x < 0) { x = 0; } UNITY_LOOP while (x > 10) { x -= 1; } return x; }");
            Assert.Empty(result.Diagnostics);
            Assert.Equal(4, Nodes(result.Root).Count(n => n.Kind == HlslNodeKind.AttributedStatement));
        }

        [Fact]
        public void MultiplicationBindsTighterThanAdditionAndAssignmentIsRightAssociative()
        {
            HlslParseResult result = Check("float f() { a = b = x + y * z; }");
            Assert.Empty(result.Diagnostics);
            HlslNode assignment = Nodes(result.Root).First(n => n.Kind == HlslNodeKind.AssignmentExpression);
            Assert.Equal(HlslNodeKind.AssignmentExpression, ((HlslNode)assignment.Elements[2]).Kind);
            HlslNode addition = Nodes(result.Root).First(n => n.Kind == HlslNodeKind.BinaryExpression);
            Assert.Equal("+", ((HlslToken)addition.Elements[1]).Text);
            Assert.Equal(HlslNodeKind.BinaryExpression, ((HlslNode)addition.Elements[2]).Kind);
        }

        [Theory]
        [InlineData("float a\nfloat b;", "b")]
        [InlineData("float f(float a { return a; } float g() { return 1; }", "g")]
        [InlineData("float f() { call(1; float next; return next; }", "next")]
        [InlineData("float f() { input.; return 1; } float after;", "after")]
        public void MissingTokensPreserveSubsequentDeclarations(string source, string expected)
        {
            HlslParseResult result = Check(source);
            Assert.NotEmpty(result.Diagnostics);
            Assert.Contains(Tokens(result.Root), t => t.Text == expected && !t.IsMissing);
            Assert.Contains(Nodes(result.Root), n => n.Kind == HlslNodeKind.Declaration && n.Elements.OfType<HlslToken>().Any(t => t.Text == expected) || n.Kind == HlslNodeKind.Function && n.Elements.OfType<HlslToken>().Any(t => t.Text == expected));
            Assert.Contains(Tokens(result.Root), t => t.IsMissing);
        }

        [Fact]
        public void MacroAndConditionalSyntaxRemainLocalAndLossless()
        {
            HlslParseResult result = Check("#if A\nWRAP_DECL(X)\nfloat a;\n#else\nfloat b;\n#endif\nfloat f() { MACRO(x); return 1; }");
            Assert.Equal(3, Nodes(result.Root).Count(n => n.Kind == HlslNodeKind.Directive));
            Assert.Contains(Nodes(result.Root), n => n.Kind == HlslNodeKind.Unknown);
            Assert.Single(Nodes(result.Root), n => n.Kind == HlslNodeKind.Function);
        }

        [Fact]
        public void AnalysisAttachesIndependentAndEmbeddedTreesWithoutPublishingTheirErrors()
        {
            DocumentStore store = new DocumentStore();
            store.Open("file:///test.shader", "shaderlab", "Shader \"中😀\" { HLSLINCLUDE\nfloat shared;\nENDHLSL SubShader { Pass { CGPROGRAM\nfloat f() { return 1; }\nENDCG } Pass { HLSLPROGRAM\nfloat f() { return 2; }\nENDHLSL } } }", 1);
            DocumentAnalysis analysis = new DocumentAnalysis(store.Get("file:///test.shader")!);
            Assert.Equal(3, analysis.EmbeddedHlsl.Count);
            Assert.NotSame(analysis.EmbeddedHlsl[1].Parse, analysis.EmbeddedHlsl[2].Parse);
            foreach (EmbeddedHlslAnalysis embedded in analysis.EmbeddedHlsl)
            {
                Assert.NotNull(embedded.Parse);
                Assert.Equal(embedded.Program.ContentSpan.End, embedded.Parse!.Root.Span.End);
                Assert.All(Tokens(embedded.Parse.Root), t => Assert.InRange(t.Span.Start, embedded.Program.ContentSpan.Start, embedded.Program.ContentSpan.End));
            }
            store.Open("file:///a.hlsl", "hlsl", "float f( {", 1);
            DocumentAnalysis independent = new DocumentAnalysis(store.Get("file:///a.hlsl")!);
            Assert.NotNull(independent.Hlsl);
            Assert.Null(independent.Parse);
            Assert.NotEmpty(independent.Hlsl!.Diagnostics);
            Assert.Empty(ShaderLab.LanguageServer.Features.DiagnosticsProvider.Build(independent).Diagnostics);
        }

        [Fact]
        public void TruncationsRandomEditsAndDeepInputTerminateLosslessly()
        {
            string source = "struct V { float2 uv; }; float4 f(V input) : SV_Target { for(int i=0;i<2;i++) { input.uv += 1; } return tex.Sample(s, input.uv); }";
            for (int i = 0; i <= source.Length; i++) { Check(source.Substring(0, i)); }
            Random random = new Random(32);
            string edited = source;
            string[] inserts = { "(", "}", "float", "\n#if X\n", "/*", "\"", ";", "[]", "😀" };
            for (int i = 0; i < 300; i++)
            {
                int start = random.Next(edited.Length + 1);
                edited = edited.Remove(start, random.Next(Math.Min(8, edited.Length - start) + 1)).Insert(start, inserts[random.Next(inserts.Length)]);
                Check(edited);
            }
            Check("float f() { " + new string('(', 5000) + "1" + new string(')', 5000) + "; }");
            Check("float f() " + new string('{', 5000) + new string('}', 5000));
            using CancellationTokenSource cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() => HlslParser.Parse(new TextSnapshot(source, 1), cancelled.Token));
        }

        private static IEnumerable<HlslNode> Nodes(HlslNode root)
        {
            Stack<HlslNode> stack = new Stack<HlslNode>(); stack.Push(root);
            while (stack.Count > 0)
            {
                HlslNode node = stack.Pop(); yield return node;
                foreach (HlslNode child in node.Elements.OfType<HlslNode>().Reverse()) { stack.Push(child); }
            }
        }
        private static IEnumerable<HlslToken> Tokens(HlslNode root)
        {
            Stack<SyntaxNode> stack = new Stack<SyntaxNode>(); stack.Push(root);
            while (stack.Count > 0)
            {
                SyntaxNode node = stack.Pop();
                if (node is HlslToken token) { yield return token; }
                else { foreach (SyntaxNode child in ((HlslNode)node).Elements.Reverse()) { stack.Push(child); } }
            }
        }
        private static HlslParseResult Check(string text, int timeoutSeconds = 5)
        {
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            HlslParseResult result = HlslParser.Parse(new TextSnapshot(text, 1), timeout.Token);
            Assert.Equal(result.Lex.Tokens, Tokens(result.Root).Where(t => !t.IsMissing));
            foreach (HlslNode node in Nodes(result.Root))
            {
                Assert.InRange(node.FullSpan.Start, 0, text.Length);
                Assert.InRange(node.FullSpan.End, node.FullSpan.Start, text.Length);
                foreach (SyntaxNode child in node.Elements)
                {
                    Assert.InRange(child.FullSpan.Start, node.FullSpan.Start, node.FullSpan.End);
                    Assert.InRange(child.FullSpan.End, child.FullSpan.Start, node.FullSpan.End);
                }
            }
            Assert.Equal(text, string.Concat(result.Lex.Tokens.Select(t => string.Concat(t.LeadingTrivia.Select(v => v.Text)) + t.Text)));
            return result;
        }
    }
}
