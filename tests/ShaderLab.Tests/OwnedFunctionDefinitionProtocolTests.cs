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
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public async Task ConstantBufferEndPreservesVertexFunctionDefinitionThroughProtocol(int pass)
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "constant-buffer-navigation.shader")).AbsoluteUri;
            const string program = "Pass { HLSLPROGRAM\n#include \"missing.hlsl\"\nCBUFFER_START(UnityPerMaterial)\nfloat4 _Tint;\nCBUFFER_END\nVertexOutput VertexFunction(VertexInput v) { VertexOutput o = (VertexOutput)0; return o; }\nENDHLSL\n}\n";
            string text = "Shader \"T\" { SubShader {\n" + program + program + "} }";
            string function = text.Split('\n')[6];
            object query = new { textDocument = new { uri }, position = new { line = 6 + pass * 8, character = function.LastIndexOf("o;", StringComparison.Ordinal) } };
            var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { diagnostics = false } })),
                Notify("initialized", "{}"), Open(uri, text, 1),
                Request(2, "textDocument/definition", JsonSerializer.Serialize(query)),
                Request(3, "shutdown", "null"), Notify("exit"));
            var definition = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 2).GetProperty("result");
            var location = Assert.Single(definition.EnumerateArray());
            Assert.Equal(uri, location.GetProperty("uri").GetString());
            var start = location.GetProperty("range").GetProperty("start");
            Assert.Equal(6 + pass * 8, start.GetProperty("line").GetInt32());
            Assert.Equal(function.IndexOf("o =", StringComparison.Ordinal), start.GetProperty("character").GetInt32());
        }

        [Theory]
        [InlineData(false, "WorldTangent", false)]
        [InlineData(false, "WorldBiTangent", false)]
        [InlineData(true, "WorldTangent", false)]
        [InlineData(true, "WorldBiTangent", false)]
        [InlineData(false, "WorldTangent", true)]
        [InlineData(true, "WorldBiTangent", true)]
        public async Task MultipleDeclarationSelfProtocolKeepsOriginalUtf16Span(bool wrapper, string name, bool malformed)
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "multi-self.shader")).AbsoluteUri;
            string header = wrapper ? "WRAP(frag, float input)" : "float Foo(float input)";
            string text = "#define WRAP(n,p) float n(p)\n#error unrelated\n" + header + "{/*😀*/LodLevelInputData lodLevelInputData = GetLodLevelInputDataInit(); uint _METALLIC = 0; float3 WorldTangent=float3(0,0,1),WorldBiTangent=" + (malformed ? "float3(1,0,)" : "float3(1,0,0)") + ";return input;}";
            // Exhaust strict preprocessing before the function without altering its
            // physical owner, so the protocol exercises the navigation-only fallback.
            int character = text.Substring(text.LastIndexOf('\n') + 1).IndexOf(name, StringComparison.Ordinal);
            text = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n" + string.Concat(Enumerable.Repeat("#if 1\n", 33)) + string.Concat(Enumerable.Repeat("#endif\n", 33)) + text + "\nENDHLSL\n} } }";
            const int queryLine = 69;
            object query = new { textDocument = new { uri }, position = new { line = queryLine, character } };
            string status = JsonSerializer.Serialize(new { command = "shaderlab.definitionStatus", arguments = new[] { query } });
            var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = Path.GetTempPath() }, diagnostics = false } })),
                Notify("initialized", "{}"), Open(uri, text, 1),
                Request(2, "textDocument/definition", JsonSerializer.Serialize(query)), Request(3, "workspace/executeCommand", status),
                Request(4, "shutdown", "null"), Notify("exit"));
            var response = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 2);
            Assert.True(response.TryGetProperty("result", out var definition), response.ToString());
            var explanation = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 3).GetProperty("result");
            if (malformed)
            {
                Assert.Empty(definition.EnumerateArray());
                Assert.Equal(0, explanation.GetProperty("candidateCount").GetInt32());
                return;
            }
            var location = Assert.Single(definition.EnumerateArray());
            Assert.Equal(uri, location.GetProperty("uri").GetString());
            var range = location.GetProperty("range");
            Assert.Equal(queryLine, range.GetProperty("start").GetProperty("line").GetInt32());
            Assert.Equal(character, range.GetProperty("start").GetProperty("character").GetInt32());
            Assert.Equal(character + name.Length, range.GetProperty("end").GetProperty("character").GetInt32());
            Assert.Equal("PhysicalDeclarationSelf", explanation.GetProperty("outcome").GetString());
            Assert.Equal(1, explanation.GetProperty("candidateCount").GetInt32());
        }
        [Theory]
        [InlineData(0)] [InlineData(1)] [InlineData(2)]
        public async Task OriginalMacroArgumentProtocolUsesNavigationFallback(int slot)
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "argument-origin.shader")).AbsoluteUri;
            string body = "WRAP(frag,float IN){float lodLevelInputData=IN;float color=1;GLOBALSNOWLOW(lodLevelInputData) URPPBRORLAMBERT(lodLevelInputData,color);return color;}";
            string prefix = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n" + string.Concat(Enumerable.Repeat("#if 1\n", 33)) + string.Concat(Enumerable.Repeat("#endif\n", 33)) + "#define WRAP(n,p) float n(p)\n#define GLOBALSNOWLOW(d) Snow(d);\n#define URPPBRORLAMBERT(d,c) Light(d,c);\n";
            string name = slot == 2 ? "color" : "lodLevelInputData";
            int call = body.IndexOf(slot == 0 ? "GLOBALSNOWLOW(" : "URPPBRORLAMBERT(", StringComparison.Ordinal);
            int character = body.IndexOf(name, call, StringComparison.Ordinal);
            int line = prefix.Count(c => c == '\n');
            object query = new { textDocument = new { uri }, position = new { line, character } };
            var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = Path.GetTempPath() }, diagnostics = false } })),
                Notify("initialized", "{}"), Open(uri, prefix + body + "\nENDHLSL } } }", 1),
                Request(2, "textDocument/definition", JsonSerializer.Serialize(query)),
                Request(3, "workspace/executeCommand", JsonSerializer.Serialize(new { command = "shaderlab.definitionStatus", arguments = new[] { query } })),
                Request(4, "shutdown", "null"), Notify("exit"));
            var definition = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 2).GetProperty("result");
            var location = Assert.Single(definition.EnumerateArray());
            Assert.Equal(body.IndexOf(name + "=", StringComparison.Ordinal), location.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
            var explanation = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 3).GetProperty("result");
            Assert.Equal("PotentialMacroArgumentOrigin", explanation.GetProperty("outcome").GetString());
            Assert.NotEmpty(explanation.GetProperty("statementEffects").EnumerateArray());
        }
        [Fact]
        public async Task OwnedFunctionDefinitionSurvivesStrictFailureAndSourceChange()
        {
            string root = Path.Combine(Path.GetTempPath(), "owned-function-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string uri = new Uri(Path.Combine(root, "host.shader")).AbsoluteUri;
                string text = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n#include \"missing.hlsl\"\nfloat Foo(float input){return input;}\nENDHLSL\n} } }";
                object query = new { textDocument = new { uri }, position = new { line = 2, character = 31 } };
                string status = JsonSerializer.Serialize(new { command = "shaderlab.definitionStatus", arguments = new[] { query } });
                var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = root }, diagnostics = false } })),
                    Notify("initialized", "{}"), Open(uri, text, 1),
                    Request(2, "textDocument/definition", JsonSerializer.Serialize(query)), Request(3, "workspace/executeCommand", status),
                    Notify("textDocument/didChange", JsonSerializer.Serialize(new { textDocument = new { uri, version = 2 }, contentChanges = new[] { new { text = text.Replace("float input", "float other") } } })),
                    Request(4, "workspace/executeCommand", status), Request(5, "shutdown", "null"), Notify("exit"));
                var definition = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 2).GetProperty("result");
                var location = Assert.Single(definition.EnumerateArray());
                Assert.Equal(16, location.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
                var explanation = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 3).GetProperty("result");
                // Disabled diagnostics leaves strict attachments lazy; physical local navigation owns this result.
                Assert.Equal("OwnedFunctionLocal", explanation.GetProperty("outcome").GetString());
                Assert.Equal("Exploratory", explanation.GetProperty("mode").GetString());
                Assert.Equal("Partial", explanation.GetProperty("coverage").GetString());
                var changed = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 4).GetProperty("result");
                Assert.Equal(0, changed.GetProperty("candidateCount").GetInt32());
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
