using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed partial class LspServerTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ImplicitModeApiChangesRetainPlatformAndOverrides(bool notification)
        {
            string Change(string api) => notification
                ? Notify("workspace/didChangeConfiguration", "{\"settings\":{\"unity\":{\"analysisProfile\":\"" + api + "\"}}}")
                : Request(api == "d3d11" ? 10 : api == "vulkan" ? 11 : 12, "workspace/executeCommand", ProfileCommand(new[] { api }));
            var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"unity\":{\"analysisVariant\":{\"platform\":\"desktop\",\"definedMacros\":{\"SHADER_TARGET\":45,\"FEATURE\":7}}}}}"), Notify("initialized", "{}"),
                Change("d3d11"), Request(2, "workspace/executeCommand", EnvironmentCommand()),
                Change("vulkan"), Request(3, "workspace/executeCommand", EnvironmentCommand()),
                Change("symbolic"), Request(4, "workspace/executeCommand", EnvironmentCommand()));
            foreach (int id in new[] { 2, 3, 4 })
            {
                var status = EnvironmentReply(session, id);
                Assert.Equal("desktop", status.GetProperty("analysisPlatform").GetString());
                Assert.Equal(id == 4 ? "symbolic" : "editor", status.GetProperty("analysisMode").GetString());
                Assert.False(status.GetProperty("variantModeExplicit").GetBoolean());
                Assert.Equal(45, status.GetProperty("variantDefinedMacros").GetProperty("SHADER_TARGET").GetInt32());
                Assert.Equal(7, status.GetProperty("variantDefinedMacros").GetProperty("FEATURE").GetInt32());
            }
        }
        [Fact]
        public async Task EditorVariantConfigurationSessionCompatibilityAndResetAreAtomic()
        {
            string Command(string json) => "{\"command\":\"shaderlab.setAnalysisVariant\",\"arguments\":[" + json + "]}";
            var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"unity\":{\"analysisProfile\":\"symbolic\"}}}"), Notify("initialized", "{}"),
                Request(2, "workspace/executeCommand", EnvironmentCommand()),
                Request(3, "workspace/executeCommand", Command("{\"mode\":\"editor\",\"definedMacros\":{\"KEYWORD\":1}}")),
                Request(4, "workspace/executeCommand", ProfileCommand(new[] { "symbolic" })),
                Notify("workspace/didChangeConfiguration", "{\"settings\":{\"unity\":{\"analysisVariant\":{\"mode\":\"invalid\"}}}}"),
                Request(5, "workspace/executeCommand", EnvironmentCommand()),
                Request(6, "workspace/executeCommand", Command("{\"definedMacros\":{\"A\":1},\"undefinedMacros\":[\"A\"]}")),
                Request(7, "workspace/executeCommand", EnvironmentCommand()),
                Request(8, "workspace/executeCommand", Command("{\"mode\":\"symbolic\"}")),
                Request(9, "workspace/executeCommand", Command("null")));
            Assert.Equal("symbolic", EnvironmentReply(session, 2).GetProperty("analysisMode").GetString());
            foreach (int id in new[] { 3, 4, 5, 7 })
            {
                Assert.Equal("editor", EnvironmentReply(session, id).GetProperty("analysisMode").GetString());
                Assert.Equal(1, EnvironmentReply(session, id).GetProperty("variantDefinedMacros").GetProperty("KEYWORD").GetInt32());
            }
            Assert.Equal(-32602, session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.GetInt32() == 6).GetProperty("error").GetProperty("code").GetInt32());
            Assert.Equal("symbolic", EnvironmentReply(session, 8).GetProperty("analysisMode").GetString());
            Assert.Equal("editor", EnvironmentReply(session, 9).GetProperty("analysisMode").GetString());
            Assert.False(EnvironmentReply(session, 9).GetProperty("variantModeExplicit").GetBoolean());
        }
    }
}
