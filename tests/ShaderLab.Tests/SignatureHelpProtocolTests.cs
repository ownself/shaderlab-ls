using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed partial class LspServerTests
    {
        [Fact]
        public async Task SignatureIntegrationArgumentCallFieldUsesExactProductionDefinitionsAndHover()
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "signature-argument-field.shader")).AbsoluteUri;
            string text = "Shader \"T\" {\nSubShader { Pass {\nHLSLPROGRAM\n" + ConditionalCallDeclarations.Replace("make()", "make(int x)", StringComparison.Ordinal) + "float use() { return make(1).field; }\nENDHLSL\n} }\n}";
            string position = JsonSerializer.Serialize(new { textDocument = new { uri }, position = new { line = 10, character = 29 } });
            var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { unity = new { analysisVariant = new { mode = "symbolic" } }, includes = new { projectRoot = Path.GetTempPath() } } })), Notify("initialized", "{}"), Open(uri, text, 1),
                Request(2, "textDocument/definition", position), Request(3, "textDocument/hover", position),
                ConditionalCallChange(uri, text.Replace("make(1)", "make(q)", StringComparison.Ordinal), 2),
                Request(4, "textDocument/definition", position), Request(5, "textDocument/hover", position),
                ConditionalCallChange(uri, text, 3), Request(6, "textDocument/definition", position), Request(7, "textDocument/hover", position));
            foreach (int id in new[] { 2, 6 }) { AssertConditionalCallDefinitions(session, id, uri, (3, 20, 25), (4, 19, 24)); }
            foreach (int id in new[] { 3, 7 }) { AssertConditionalCallHover(session, id); }
            Assert.Empty(ConditionalCallResult(session, 4).EnumerateArray());
            Assert.Equal(JsonValueKind.Null, ConditionalCallResult(session, 5).ValueKind);
            AssertConditionalCallProtocolHealthy(session, 7);
        }
        [Fact]
        public async Task ScalarConversionProtocolOverlapAndRestorationKeepMemberAndSignatureProvenance()
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "scalar-conversion-protocol.shader")).AbsoluteUri;
            string text = "Shader \"T\" { SubShader { Pass {\nHLSLPROGRAM\nstruct S { float field; };\nS make(float x); S make(int2 x);\nint v; float use(){return make(v).field;}\nENDHLSL\n} } }";
            string Position(int character) => JsonSerializer.Serialize(new { textDocument = new { uri }, position = new { line = 4, character } });
            int member = text.Split('\n')[4].IndexOf(".field", StringComparison.Ordinal) + 2;
            int argument = text.Split('\n')[4].IndexOf("make(v)", StringComparison.Ordinal) + 5;
            var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = Path.GetTempPath() } } })), Notify("initialized", "{}"), Open(uri, text, 1),
                Request(2, "textDocument/definition", Position(member)), Request(3, "textDocument/hover", Position(member)), Request(4, "textDocument/signatureHelp", Position(argument)),
                ConditionalCallChange(uri, text.Replace("S make(int2 x)", "S make(int x)", StringComparison.Ordinal), 2),
                Request(5, "textDocument/definition", Position(member)), Request(6, "textDocument/hover", Position(member)), Request(7, "textDocument/signatureHelp", Position(argument)),
                ConditionalCallChange(uri, text, 3), Request(8, "textDocument/definition", Position(member)), Request(9, "textDocument/hover", Position(member)), Request(10, "textDocument/signatureHelp", Position(argument)));
            foreach (int id in new[] { 2, 8 }) { AssertConditionalCallDefinitions(session, id, uri, (2, 17, 22)); }
            foreach (int id in new[] { 3, 9 }) { Assert.Contains("Field float field", ConditionalCallResult(session, id).GetProperty("contents").GetProperty("value").GetString()); }
            foreach (int id in new[] { 4, 10 })
            {
                var help = ConditionalCallResult(session, id);
                Assert.Single(help.GetProperty("signatures").EnumerateArray());
                Assert.Contains("make(float x)", help.GetProperty("signatures")[0].GetProperty("label").GetString());
                Assert.False(help.TryGetProperty("activeSignature", out _));
            }
            Assert.Empty(ConditionalCallResult(session, 5).EnumerateArray());
            Assert.Equal(JsonValueKind.Null, ConditionalCallResult(session, 6).ValueKind);
            var overlap = ConditionalCallResult(session, 7);
            Assert.Equal(2, overlap.GetProperty("signatures").GetArrayLength());
            Assert.False(overlap.TryGetProperty("activeSignature", out _));
            Assert.Equal(ConditionalCallResult(session, 4).GetRawText(), ConditionalCallResult(session, 10).GetRawText());
            AssertConditionalCallProtocolHealthy(session, 10);
        }
        [Fact]
        public async Task FixedArrayProtocolUnknownExtentEditAndRestorationKeepMemberAndSignatureProvenance()
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "fixed-array-protocol.shader")).AbsoluteUri;
            string text = "Shader \"T\" { SubShader { Pass {\nHLSLPROGRAM\nstruct S { float field; };\nS make(float x[2]); S make(int x[2]);\nfloat v[2]; float use(){return make(v).field;}\nENDHLSL\n} } }";
            string Position(int character) => JsonSerializer.Serialize(new { textDocument = new { uri }, position = new { line = 4, character } });
            int member = text.Split('\n')[4].IndexOf(".field", StringComparison.Ordinal) + 2;
            int argument = text.Split('\n')[4].IndexOf("make(v)", StringComparison.Ordinal) + 5;
            var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = Path.GetTempPath() } } })), Notify("initialized", "{}"), Open(uri, text, 1),
                Request(2, "textDocument/definition", Position(member)), Request(3, "textDocument/hover", Position(member)), Request(4, "textDocument/signatureHelp", Position(argument)),
                ConditionalCallChange(uri, text.Replace("v[2]", "v[N]", StringComparison.Ordinal), 2),
                Request(5, "textDocument/definition", Position(member)), Request(6, "textDocument/hover", Position(member)), Request(7, "textDocument/signatureHelp", Position(argument)),
                ConditionalCallChange(uri, text, 3), Request(8, "textDocument/definition", Position(member)), Request(9, "textDocument/hover", Position(member)), Request(10, "textDocument/signatureHelp", Position(argument)));
            foreach (int id in new[] { 2, 8 }) { AssertConditionalCallDefinitions(session, id, uri, (2, 17, 22)); }
            foreach (int id in new[] { 3, 9 }) { Assert.Contains("Field float field", ConditionalCallResult(session, id).GetProperty("contents").GetProperty("value").GetString()); }
            foreach (int id in new[] { 4, 10 })
            {
                var help = ConditionalCallResult(session, id);
                Assert.Single(help.GetProperty("signatures").EnumerateArray());
                Assert.Contains("make(float[2] x)", help.GetProperty("signatures")[0].GetProperty("label").GetString());
            }
            Assert.Empty(ConditionalCallResult(session, 5).EnumerateArray());
            foreach (int id in new[] { 6, 7 }) { Assert.Equal(JsonValueKind.Null, ConditionalCallResult(session, id).ValueKind); }
            Assert.Equal(ConditionalCallResult(session, 4).GetRawText(), ConditionalCallResult(session, 10).GetRawText());
            AssertConditionalCallProtocolHealthy(session, 10);
        }
        [Fact]
        public async Task NormalizeCallProtocolUnknownEditAndRestorationKeepMemberAndSignatureProvenance()
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "normalize-call-protocol.shader")).AbsoluteUri;
            string text = "Shader \"T\" { SubShader { Pass {\nHLSLPROGRAM\nstruct S { float field; };\nS make(float3 x); S make(int3 x);\nfloat3 v; float use(){return make(normalize(v)).field;}\nENDHLSL\n} } }";
            string Position(int character) => JsonSerializer.Serialize(new { textDocument = new { uri }, position = new { line = 4, character } });
            int member = text.Split('\n')[4].IndexOf(".field", StringComparison.Ordinal) + 2;
            int argument = text.Split('\n')[4].IndexOf("normalize(v)", StringComparison.Ordinal);
            var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = Path.GetTempPath() } } })), Notify("initialized", "{}"), Open(uri, text, 1),
                Request(2, "textDocument/definition", Position(member)), Request(3, "textDocument/hover", Position(member)), Request(4, "textDocument/signatureHelp", Position(argument)),
                ConditionalCallChange(uri, text.Replace("normalize(v)", "normalize(q)", StringComparison.Ordinal), 2),
                Request(5, "textDocument/definition", Position(member)), Request(6, "textDocument/hover", Position(member)), Request(7, "textDocument/signatureHelp", Position(argument)),
                ConditionalCallChange(uri, text, 3), Request(8, "textDocument/definition", Position(member)), Request(9, "textDocument/hover", Position(member)), Request(10, "textDocument/signatureHelp", Position(argument)));
            foreach (int id in new[] { 2, 8 }) { AssertConditionalCallDefinitions(session, id, uri, (2, 17, 22)); }
            foreach (int id in new[] { 3, 9 }) { Assert.Contains("Field float field", ConditionalCallResult(session, id).GetProperty("contents").GetProperty("value").GetString()); }
            foreach (int id in new[] { 4, 10 })
            {
                var help = ConditionalCallResult(session, id);
                Assert.Single(help.GetProperty("signatures").EnumerateArray());
                Assert.Contains("make(float3 x)", help.GetProperty("signatures")[0].GetProperty("label").GetString());
            }
            Assert.Empty(ConditionalCallResult(session, 5).EnumerateArray());
            foreach (int id in new[] { 6, 7 }) { Assert.Equal(JsonValueKind.Null, ConditionalCallResult(session, id).ValueKind); }
            Assert.Equal(ConditionalCallResult(session, 4).GetRawText(), ConditionalCallResult(session, 10).GetRawText());
            AssertConditionalCallProtocolHealthy(session, 10);
        }
        [Fact]
        public async Task ArithmeticCallProtocolUnknownEditAndRestorationKeepMemberAndSignatureProvenance()
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "arithmetic-call-protocol.shader")).AbsoluteUri;
            string text = "Shader \"T\" { SubShader { Pass {\nHLSLPROGRAM\nstruct S { float field; };\nS make(float x); S make(int3 x);\nint v; float use(){return make(v+1).field;}\nENDHLSL\n} } }";
            string Position(int character) => JsonSerializer.Serialize(new { textDocument = new { uri }, position = new { line = 4, character } });
            int member = text.Split('\n')[4].IndexOf(".field", StringComparison.Ordinal) + 2;
            int argument = text.Split('\n')[4].IndexOf("make(v+1)", StringComparison.Ordinal) + 5;
            var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = Path.GetTempPath() } } })), Notify("initialized", "{}"), Open(uri, text, 1),
                Request(2, "textDocument/definition", Position(member)), Request(3, "textDocument/hover", Position(member)), Request(4, "textDocument/signatureHelp", Position(argument)),
                ConditionalCallChange(uri, text.Replace("make(v+1)", "make(v%1)", StringComparison.Ordinal), 2),
                Request(5, "textDocument/definition", Position(member)), Request(6, "textDocument/hover", Position(member)), Request(7, "textDocument/signatureHelp", Position(argument)),
                ConditionalCallChange(uri, text, 3), Request(8, "textDocument/definition", Position(member)), Request(9, "textDocument/hover", Position(member)), Request(10, "textDocument/signatureHelp", Position(argument)));
            foreach (int id in new[] { 2, 8 }) { AssertConditionalCallDefinitions(session, id, uri, (2, 17, 22)); }
            foreach (int id in new[] { 3, 9 }) { Assert.Contains("Field float field", ConditionalCallResult(session, id).GetProperty("contents").GetProperty("value").GetString()); }
            foreach (int id in new[] { 4, 10 })
            {
                var help = ConditionalCallResult(session, id);
                Assert.Single(help.GetProperty("signatures").EnumerateArray());
                Assert.Contains("make(float x)", help.GetProperty("signatures")[0].GetProperty("label").GetString());
                Assert.False(help.TryGetProperty("activeSignature", out _));
            }
            Assert.Empty(ConditionalCallResult(session, 5).EnumerateArray());
            foreach (int id in new[] { 6, 7 }) { Assert.Equal(JsonValueKind.Null, ConditionalCallResult(session, id).ValueKind); }
            Assert.Equal(ConditionalCallResult(session, 4).GetRawText(), ConditionalCallResult(session, 10).GetRawText());
            AssertConditionalCallProtocolHealthy(session, 10);
        }
        [Fact]
        public async Task VectorCallProtocolUnknownEditAndRestorationKeepMemberAndSignatureProvenance()
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "vector-call-protocol.shader")).AbsoluteUri;
            string text = "Shader \"T\" { SubShader { Pass {\nHLSLPROGRAM\nstruct S { float field; };\nS make(float2 x); S make(int3 x);\nfloat2 v; float use(){return make(v).field;}\nENDHLSL\n} } }";
            string Position(int character) => JsonSerializer.Serialize(new { textDocument = new { uri }, position = new { line = 4, character } });
            int member = text.Split('\n')[4].IndexOf(".field", StringComparison.Ordinal) + 2;
            int argument = text.Split('\n')[4].IndexOf("make(v)", StringComparison.Ordinal) + 5;
            var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = Path.GetTempPath() } } })), Notify("initialized", "{}"), Open(uri, text, 1),
                Request(2, "textDocument/definition", Position(member)), Request(3, "textDocument/hover", Position(member)), Request(4, "textDocument/signatureHelp", Position(argument)),
                ConditionalCallChange(uri, text.Replace("make(v)", "make(q)", StringComparison.Ordinal), 2),
                Request(5, "textDocument/definition", Position(member)), Request(6, "textDocument/hover", Position(member)), Request(7, "textDocument/signatureHelp", Position(argument)),
                ConditionalCallChange(uri, text, 3), Request(8, "textDocument/definition", Position(member)), Request(9, "textDocument/hover", Position(member)), Request(10, "textDocument/signatureHelp", Position(argument)));
            foreach (int id in new[] { 2, 8 }) { AssertConditionalCallDefinitions(session, id, uri, (2, 17, 22)); }
            foreach (int id in new[] { 3, 9 }) { Assert.Contains("Field float field", ConditionalCallResult(session, id).GetProperty("contents").GetProperty("value").GetString()); }
            foreach (int id in new[] { 4, 10 })
            {
                var help = ConditionalCallResult(session, id);
                Assert.Single(help.GetProperty("signatures").EnumerateArray());
                Assert.Contains("make(float2 x)", help.GetProperty("signatures")[0].GetProperty("label").GetString());
                Assert.False(help.TryGetProperty("activeSignature", out _));
            }
            Assert.Empty(ConditionalCallResult(session, 5).EnumerateArray());
            foreach (int id in new[] { 6, 7 }) { Assert.Equal(JsonValueKind.Null, ConditionalCallResult(session, id).ValueKind); }
            Assert.Equal(ConditionalCallResult(session, 4).GetRawText(), ConditionalCallResult(session, 10).GetRawText());
            AssertConditionalCallProtocolHealthy(session, 10);
        }
        [Fact]
        public async Task SwizzleCallProtocolUnknownEditAndRestorationKeepMemberAndSignatureProvenance()
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "swizzle-call-protocol.shader")).AbsoluteUri;
            string text = "Shader \"T\" { SubShader { Pass {\nHLSLPROGRAM\nstruct S { float field; };\nS make(float2 x); S make(int3 x);\nfloat3 v; float use(){return make(v.yx).field;}\nENDHLSL\n} } }";
            string Position(int character) => JsonSerializer.Serialize(new { textDocument = new { uri }, position = new { line = 4, character } });
            int member = text.Split('\n')[4].IndexOf(".field", StringComparison.Ordinal) + 2;
            int argument = text.Split('\n')[4].IndexOf("make(v.yx)", StringComparison.Ordinal) + 5;
            var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = Path.GetTempPath() } } })), Notify("initialized", "{}"), Open(uri, text, 1),
                Request(2, "textDocument/definition", Position(member)), Request(3, "textDocument/hover", Position(member)), Request(4, "textDocument/signatureHelp", Position(argument)),
                ConditionalCallChange(uri, text.Replace("make(v.yx)", "make(v.wx)", StringComparison.Ordinal), 2),
                Request(5, "textDocument/definition", Position(member)), Request(6, "textDocument/hover", Position(member)), Request(7, "textDocument/signatureHelp", Position(argument)),
                ConditionalCallChange(uri, text, 3), Request(8, "textDocument/definition", Position(member)), Request(9, "textDocument/hover", Position(member)), Request(10, "textDocument/signatureHelp", Position(argument)));
            foreach (int id in new[] { 2, 8 }) { AssertConditionalCallDefinitions(session, id, uri, (2, 17, 22)); }
            foreach (int id in new[] { 3, 9 }) { Assert.Contains("Field float field", ConditionalCallResult(session, id).GetProperty("contents").GetProperty("value").GetString()); }
            foreach (int id in new[] { 4, 10 })
            {
                var help = ConditionalCallResult(session, id);
                Assert.Single(help.GetProperty("signatures").EnumerateArray());
                Assert.Contains("make(float2 x)", help.GetProperty("signatures")[0].GetProperty("label").GetString());
                Assert.False(help.TryGetProperty("activeSignature", out _));
            }
            Assert.Empty(ConditionalCallResult(session, 5).EnumerateArray());
            foreach (int id in new[] { 6, 7 }) { Assert.Equal(JsonValueKind.Null, ConditionalCallResult(session, id).ValueKind); }
            Assert.Equal(ConditionalCallResult(session, 4).GetRawText(), ConditionalCallResult(session, 10).GetRawText());
            AssertConditionalCallProtocolHealthy(session, 10);
        }
        [Fact]
        public async Task FixedArrayDependencyOverlayCloseRestoresAtUnchangedMainVersion()
        {
            string root = Path.Combine(Path.GetTempPath(), "array-call-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string file = Path.Combine(root, "arrays.hlsl");
                string declarations = "struct S { float field; };\nS make(float x[2]);\n";
                File.WriteAllText(file, declarations);
                string dependency = new Uri(file).AbsoluteUri, uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
                string text = "Shader \"T\" {\nHLSLINCLUDE\n#include \"arrays.hlsl\"\nfloat v[2]; float use(){return make(v).field;}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
                string position = JsonSerializer.Serialize(new { textDocument = new { uri }, position = new { line = 3, character = text.Split('\n')[3].IndexOf(".field", StringComparison.Ordinal) + 2 } });
                var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = root } } })), Notify("initialized", "{}"), Open(uri, text, 1),
                    Request(2, "textDocument/definition", position), Request(3, "textDocument/hover", position),
                    Notify("textDocument/didOpen", JsonSerializer.Serialize(new { textDocument = new { uri = dependency, languageId = "hlsl", version = 1, text = declarations.Replace("x[2]", "x[N]", StringComparison.Ordinal) } })),
                    Request(4, "textDocument/definition", position), Request(5, "textDocument/hover", position),
                    Notify("textDocument/didClose", JsonSerializer.Serialize(new { textDocument = new { uri = dependency } })),
                    Request(6, "textDocument/definition", position), Request(7, "textDocument/hover", position));
                foreach (int id in new[] { 2, 6 }) { AssertConditionalCallDefinitions(session, id, dependency, (0, 17, 22)); }
                foreach (int id in new[] { 3, 7 }) { Assert.Contains("Field float field", ConditionalCallResult(session, id).GetProperty("contents").GetProperty("value").GetString()); }
                Assert.Empty(ConditionalCallResult(session, 4).EnumerateArray());
                Assert.Equal(JsonValueKind.Null, ConditionalCallResult(session, 5).ValueKind);
                Assert.Equal(1, session.Server.Documents.Get(uri)!.Snapshot.Version);
                AssertConditionalCallProtocolHealthy(session, 7);
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public async Task SharedVectorCallDependencyOverlayPreservesOriginalFieldUriAndSuppressesUnknown()
        {
            string root = Path.Combine(Path.GetTempPath(), "vector-call-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string file = Path.Combine(root, "vectors.hlsl");
                string declarations = "struct S { float field; };\nS make(float2 x);\n";
                File.WriteAllText(file, declarations);
                string dependency = new Uri(file).AbsoluteUri, uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
                string text = "Shader \"T\" {\nHLSLINCLUDE\n#include \"vectors.hlsl\"\nfloat2 v; float use(){return make(v).field;}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
                string position = JsonSerializer.Serialize(new { textDocument = new { uri }, position = new { line = 3, character = text.Split('\n')[3].IndexOf(".field", StringComparison.Ordinal) + 2 } });
                var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = root } } })), Notify("initialized", "{}"), Open(uri, text, 1),
                    Request(2, "textDocument/definition", position), Request(3, "textDocument/hover", position),
                    Notify("textDocument/didOpen", JsonSerializer.Serialize(new { textDocument = new { uri = dependency, languageId = "hlsl", version = 1, text = declarations.Replace("S make", "Missing make", StringComparison.Ordinal) } })),
                    Request(4, "textDocument/definition", position), Request(5, "textDocument/hover", position),
                    Notify("textDocument/didClose", JsonSerializer.Serialize(new { textDocument = new { uri = dependency } })),
                    Request(6, "textDocument/definition", position), Request(7, "textDocument/hover", position));
                foreach (int id in new[] { 2, 6 }) { AssertConditionalCallDefinitions(session, id, dependency, (0, 17, 22)); }
                foreach (int id in new[] { 3, 7 }) { Assert.Contains("Field float field", ConditionalCallResult(session, id).GetProperty("contents").GetProperty("value").GetString()); }
                Assert.Empty(ConditionalCallResult(session, 4).EnumerateArray());
                Assert.Equal(JsonValueKind.Null, ConditionalCallResult(session, 5).ValueKind);
                Assert.Equal(1, session.Server.Documents.Get(uri)!.Snapshot.Version);
                AssertConditionalCallProtocolHealthy(session, 7);
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public async Task BalancedSignatureSlotsRetainDiagnosticsAndRestoreCompleteWireResult()
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "signature-slots.shader")).AbsoluteUri;
            string declarations = "float f(int a,int b); float f(int c,int d,int e); float z();";
            string Text(string call) => "Shader \"T\" { SubShader { Pass {\nHLSLPROGRAM\n" + declarations + "\nfloat use(){return " + call + ";}\nENDHLSL\n} } }";
            string Position(string call, int slot) => JsonSerializer.Serialize(new { textDocument = new { uri }, position = new { line = 3, character = "float use(){return ".Length + call.IndexOf('(') + 1 + slot } });
            string complete = Text("f(1,2)");
            var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = Path.GetTempPath() } } })), Notify("initialized", "{}"), Open(uri, complete, 1),
                Request(2, "textDocument/signatureHelp", Position("f(1,2)", 0)),
                ConditionalCallChange(uri, Text("f(,)"), 2), Request(3, "textDocument/signatureHelp", Position("f(,)", 0)),
                Request(4, "textDocument/signatureHelp", Position("f(,)", 1)),
                ConditionalCallChange(uri, Text("f(1,)"), 3), Request(5, "textDocument/signatureHelp", Position("f(1,)", 2)),
                ConditionalCallChange(uri, Text("f(missing,)"), 4), Request(6, "textDocument/signatureHelp", Position("f(missing,)", 8)),
                ConditionalCallChange(uri, complete, 5), Request(7, "textDocument/signatureHelp", Position("f(1,2)", 0)),
                ConditionalCallChange(uri, Text("z()"), 6), Request(8, "textDocument/signatureHelp", Position("z()", 0)));
            foreach (var stage in new[] { (2, 0, 1), (3, 0, 2), (4, 1, 2), (5, 1, 2), (7, 0, 1) })
            {
                var result = ConditionalCallResult(session, stage.Item1);
                Assert.Equal(stage.Item2, result.GetProperty("activeParameter").GetInt32());
                Assert.False(result.TryGetProperty("activeSignature", out _));
                Assert.Equal(stage.Item3, result.GetProperty("signatures").GetArrayLength());
                var signatures = result.GetProperty("signatures").EnumerateArray().ToArray();
                Assert.Equal(new[] { "int a", "int b" }, signatures[0].GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("label").GetString()).ToArray());
                Assert.Equal("float f(int a, int b) — candidate; overload/variant not selected", signatures[0].GetProperty("label").GetString());
                if (stage.Item3 == 2)
                {
                    Assert.Equal(new[] { "int c", "int d", "int e" }, signatures[1].GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("label").GetString()).ToArray());
                    Assert.All(signatures, s => Assert.Contains("empty slots are not applicability evidence", s.GetProperty("documentation").GetString()));
                }
            }
            Assert.Equal(JsonValueKind.Null, ConditionalCallResult(session, 6).ValueKind);
            Assert.Equal(ConditionalCallResult(session, 2).GetRawText(), ConditionalCallResult(session, 7).GetRawText());
            var zero = ConditionalCallResult(session, 8);
            Assert.False(zero.TryGetProperty("activeParameter", out _));
            Assert.False(zero.TryGetProperty("activeSignature", out _));
            Assert.Empty(zero.GetProperty("signatures")[0].GetProperty("parameters").EnumerateArray());
            var reports = ConditionalCallPublications(session, uri);
            Assert.Equal(6, reports.Length);
            var bounds = new[] { (1, 2), (2, 3), (4, 5), (5, 6), (6, 7), (7, 8) };
            for (int i = 0; i < reports.Length; i++)
            {
                var publication = reports[i].message.GetProperty("params");
                Assert.Equal(i + 1, publication.GetProperty("version").GetInt32());
                Assert.InRange(reports[i].index, ConditionalCallResponseIndex(session, bounds[i].Item1) + 1, ConditionalCallResponseIndex(session, bounds[i].Item2) - 1);
                // Embedded HLSL parser diagnostics are retained internally but are not
                // part of the current public diagnostic set (only selected lexer errors).
                Assert.Empty(publication.GetProperty("diagnostics").EnumerateArray());
            }
            AssertConditionalCallProtocolHealthy(session, 8);
        }
        [Fact]
        public async Task CompleteSignatureHelpFramedProtocolCapabilitiesAndVersionedUnknown()
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "signature-help-protocol.shader")).AbsoluteUri;
            string text = "Shader \"T\" { SubShader { Pass {\nHLSLPROGRAM\nfloat f(int x); int f(int y); float use(){return f(1);}\nENDHLSL\n} } }";
            int character = text.Split('\n')[2].LastIndexOf("f(1", StringComparison.Ordinal) + 2;
            string position = "{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":2,\"character\":" + character + "}}";
            string init = "{\"initializationOptions\":{\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(Path.GetTempPath()) + "\"}}}";
            var session = await Run(Request(1, "initialize", init), Notify("initialized", "{}"), Open(uri, text, 1),
                Request(2, "textDocument/signatureHelp", position),
                ConditionalCallChange(uri, text.Replace("f(1)", "f(q)", StringComparison.Ordinal), 2), Request(3, "textDocument/signatureHelp", position),
                ConditionalCallChange(uri, text, 3), Request(4, "textDocument/signatureHelp", position),
                Notify("textDocument/signatureHelp", position), Request(5, "textDocument/signatureHelp", position),
                Request(6, "textDocument/signatureHelp", "{\"textDocument\":{\"uri\":\"unopened:///x.hlsl\"},\"position\":{\"line\":0,\"character\":0}}"));
            var capability = ConditionalCallResult(session, 1).GetProperty("capabilities").GetProperty("signatureHelpProvider");
            Assert.Equal(new[] { "(", "," }, capability.GetProperty("triggerCharacters").EnumerateArray().Select(v => v.GetString()).ToArray());
            foreach (int id in new[] { 2, 4, 5 })
            {
                var result = ConditionalCallResult(session, id);
                Assert.Equal(0, result.GetProperty("activeParameter").GetInt32()); Assert.False(result.TryGetProperty("activeSignature", out _));
                Assert.Equal(2, result.GetProperty("signatures").GetArrayLength());
                Assert.All(result.GetProperty("signatures").EnumerateArray(), s => {
                    Assert.Contains("candidate; overload/variant not selected", s.GetProperty("label").GetString());
                    Assert.Equal(JsonValueKind.String, s.GetProperty("parameters")[0].GetProperty("label").ValueKind);
                });
            }
            Assert.Equal(JsonValueKind.Null, ConditionalCallResult(session, 3).ValueKind);
            Assert.Equal(ConditionalCallResult(session, 2).GetRawText(), ConditionalCallResult(session, 4).GetRawText());
            var error = Assert.Single(session.Messages, m => m.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.GetInt32() == 6);
            Assert.Equal(-32602, error.GetProperty("error").GetProperty("code").GetInt32());
            Assert.Equal(3, session.Server.Documents.Get(uri)!.Snapshot.Version);
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task IncludedSignatureRefreshesThroughRealShaderProtocol(bool balancedSlot)
        {
            string root = Path.Combine(Path.GetTempPath(), "signature-help-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string file = Path.Combine(root, "functions.hlsl"); File.WriteAllText(file, balancedSlot ? "float f(int x,int y);" : "float f(int x);");
                string header = new Uri(file).AbsoluteUri; string uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
                string text = "Shader \"T\" { SubShader { Pass {\nHLSLPROGRAM\n#include \"functions.hlsl\"\nfloat use(){return f(1);}\nENDHLSL\n} } }";
                if (balancedSlot) { text = text.Replace("f(1)", "f(1,)", StringComparison.Ordinal); }
                string position = JsonSerializer.Serialize(new { textDocument = new { uri }, position = new { line = 3, character = balancedSlot ? 23 : 21 } });
                var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(root) + "\"}}}"), Notify("initialized", "{}"),
                    Open(uri, text, 1), Request(2, "textDocument/signatureHelp", position),
                    Notify("textDocument/didOpen", JsonSerializer.Serialize(new { textDocument = new { uri = header, languageId = "hlsl", version = 1, text = balancedSlot ? "int f(int changed,int other);" : "int f(int changed);" } })), Request(3, "textDocument/signatureHelp", position),
                    ConditionalCallChange(header, "float f(float2 mismatch);", 2), Request(4, "textDocument/signatureHelp", position),
                    Notify("textDocument/didClose", "{\"textDocument\":{\"uri\":\"" + header + "\"}}"), Request(5, "textDocument/signatureHelp", position));
                Assert.Contains(balancedSlot ? "float f(int x, int y)" : "float f(int x)", ConditionalCallResult(session, 2).GetProperty("signatures")[0].GetProperty("label").GetString());
                Assert.Contains(balancedSlot ? "int f(int changed, int other)" : "int f(int changed)", ConditionalCallResult(session, 3).GetProperty("signatures")[0].GetProperty("label").GetString());
                Assert.Equal(JsonValueKind.Null, ConditionalCallResult(session, 4).ValueKind);
                Assert.Equal(ConditionalCallResult(session, 2).GetRawText(), ConditionalCallResult(session, 5).GetRawText());
                Assert.Equal(1, session.Server.Documents.Get(uri)!.Snapshot.Version);
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
