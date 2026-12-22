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
        public async Task GlobalVectorSelectionUsesActualProgramAndRefreshesWrittenHover()
        {
            string root = Path.Combine(Path.GetTempPath(), "global-vector-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string uri = new Uri(Path.Combine(root, "host.shader")).AbsoluteUri;
                const string text = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n#include \"missing.hlsl\"\n#define WRAP(n,p) float n(p)\nfloat4 value;\nWRAP(f,float input){return value.xy;}\nENDHLSL\n} Pass { HLSLPROGRAM\nhalf3 value;\nENDHLSL\n} } }";
                var name = new { textDocument = new { uri }, position = new { line = 4, character = 27 } };
                var selection = new { textDocument = new { uri }, position = new { line = 4, character = 33 } };
                var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = root }, diagnostics = false } })),
                    Notify("initialized", "{}"), Open(uri, text, 1),
                    Request(2, "textDocument/definition", JsonSerializer.Serialize(name)),
                    Request(3, "textDocument/definition", JsonSerializer.Serialize(selection)),
                    Request(4, "textDocument/hover", JsonSerializer.Serialize(selection)),
                    Notify("textDocument/didChange", JsonSerializer.Serialize(new { textDocument = new { uri, version = 2 }, contentChanges = new[] { new { text = text.Replace("float4 value", "half3 value") } } })),
                    Request(5, "textDocument/hover", JsonSerializer.Serialize(selection)),
                    Request(6, "shutdown", "null"), Notify("exit"));
                JsonElement Result(int id) => session.Messages.Single(m => m.TryGetProperty("id", out var value) && value.GetInt32() == id).GetProperty("result");
                foreach (int id in new[] { 2, 3 })
                {
                    var location = Assert.Single(Result(id).EnumerateArray());
                    Assert.Equal(3, location.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
                    Assert.Equal(7, location.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
                }
                Assert.Contains("float4.xy -> float2", Result(4).GetProperty("contents").GetProperty("value").GetString());
                Assert.Contains("half3.xy -> half2", Result(5).GetProperty("contents").GetProperty("value").GetString());
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public async Task RecognizedLocalDeclarationDefinitionReturnsExactOriginalName()
        {
            const string uri = "file:///declaration-self.shader";
            const string text = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\nfloat f(float input){float local=input;return local;}\nENDHLSL\n} } }";
            var query = new { textDocument = new { uri }, position = new { line = 1, character = 27 } };
            var session = await Run(Request(1, "initialize", "{}"), Notify("initialized", "{}"), Open(uri, text, 1),
                Request(2, "textDocument/definition", JsonSerializer.Serialize(query)),
                Request(3, "shutdown", "null"), Notify("exit"));
            var result = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 2).GetProperty("result");
            var location = Assert.Single(result.EnumerateArray());
            Assert.Equal(uri, location.GetProperty("uri").GetString());
            Assert.Equal(1, location.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
            Assert.Equal(27, location.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
        }
        [Fact]
        public async Task PhysicalTrailingSwizzleHoverUsesWrittenVectorAndDefinitionUsesFieldOrigin()
        {
            string root = Path.Combine(Path.GetTempPath(), "physical-swizzle-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string uri = new Uri(Path.Combine(root, "host.shader")).AbsoluteUri;
                string text = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n#include \"missing.hlsl\"\n#define WRAP(n,p) float n(p)\nstruct S{float4 field;};\nWRAP(f,S receiver){return receiver.field.xy;}\nENDHLSL\n} } }";
                var query = new { textDocument = new { uri }, position = new { line = 4, character = 41 } };
                var fieldQuery = new { textDocument = new { uri }, position = new { line = 4, character = 39 } };
                var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = root }, diagnostics = false } })),
                    Notify("initialized", "{}"), Open(uri, text, 1),
                    Request(2, "textDocument/hover", JsonSerializer.Serialize(query)),
                    Request(3, "textDocument/definition", JsonSerializer.Serialize(query)),
                    Request(6, "textDocument/hover", JsonSerializer.Serialize(fieldQuery)),
                    Request(7, "textDocument/definition", JsonSerializer.Serialize(fieldQuery)),
                    Notify("textDocument/didChange", JsonSerializer.Serialize(new { textDocument = new { uri, version = 2 }, contentChanges = new[] { new { text = text.Replace("float4 field", "half3 field") } } })),
                    Request(4, "textDocument/hover", JsonSerializer.Serialize(query)),
                    Request(5, "shutdown", "null"), Notify("exit"));
                JsonElement Result(int id) => session.Messages.Single(m => m.TryGetProperty("id", out var value) && value.GetInt32() == id).GetProperty("result");
                Assert.Contains("float4.xy -> float2", Result(2).GetProperty("contents").GetProperty("value").GetString());
                var origin = Assert.Single(Result(3).EnumerateArray());
                Assert.Equal(uri, origin.GetProperty("uri").GetString());
                Assert.Equal(3, origin.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
                Assert.Equal(16, origin.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
                Assert.Contains("float4 field;", Result(6).GetProperty("contents").GetProperty("value").GetString());
                var field = Assert.Single(Result(7).EnumerateArray());
                Assert.Equal(uri, field.GetProperty("uri").GetString());
                Assert.Equal(3, field.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
                Assert.Equal(16, field.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
                Assert.Contains("half3.xy -> half2", Result(4).GetProperty("contents").GetProperty("value").GetString());
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
