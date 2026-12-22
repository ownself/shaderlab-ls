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
        private static string ProfileCommand(object? arguments) => JsonSerializer.Serialize(new { command = "shaderlab.setAnalysisProfile", arguments });

        [Fact]
        public async Task AnalysisProfileConfigurationAndSessionAreAtomicAndOmissionRetainsActiveChoice()
        {
            var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"includes\":null}}"), Notify("initialized", "{}"),
                Request(2, "workspace/executeCommand", EnvironmentCommand()),
                Request(3, "workspace/executeCommand", ProfileCommand(new[] { "vulkan" })),
                Notify("workspace/didChangeConfiguration", "{\"settings\":{\"diagnostics\":false}}"),
                Request(4, "workspace/executeCommand", EnvironmentCommand()),
                Notify("workspace/didChangeConfiguration", "{\"settings\":{\"includes\":\"auto\",\"unity\":{\"analysisProfile\":null}}}"),
                Request(5, "workspace/executeCommand", EnvironmentCommand()),
                Request(6, "workspace/executeCommand", ProfileCommand(new[] { "D3D11" })),
                Request(7, "workspace/executeCommand", ProfileCommand(null)),
                Request(8, "workspace/executeCommand", ProfileCommand(new[] { "d3d11", "vulkan" })),
                Request(9, "workspace/executeCommand", EnvironmentCommand()),
                Notify("workspace/didChangeConfiguration", "{\"settings\":{\"unity\":{\"analysisProfile\":\"gles3\"}}}"),
                Request(10, "workspace/executeCommand", EnvironmentCommand()),
                Request(11, "workspace/executeCommand", ProfileCommand(new[] { "symbolic" })),
                Request(12, "workspace/executeCommand", ProfileCommand(new[] { "symbolic" })));
            Assert.Equal("d3d11", EnvironmentReply(session, 2).GetProperty("analysisProfile").GetString());
            Assert.Equal("default", EnvironmentReply(session, 2).GetProperty("profileSource").GetString());
            foreach (int id in new[] { 4, 5, 9 })
            {
                var status = EnvironmentReply(session, id);
                Assert.Equal("vulkan", status.GetProperty("analysisProfile").GetString());
                Assert.Equal("session", status.GetProperty("profileSource").GetString());
                Assert.True(status.GetProperty("disabled").GetBoolean());
                Assert.Empty(status.GetProperty("definedMacros").EnumerateObject());
                Assert.Empty(status.GetProperty("undefinedMacros").EnumerateArray());
            }
            foreach (int id in new[] { 6, 7, 8 })
            {
                var error = session.Messages.Single(m => m.TryGetProperty("id", out var value) && value.ValueKind == JsonValueKind.Number && value.GetInt32() == id).GetProperty("error");
                Assert.Equal(-32602, error.GetProperty("code").GetInt32());
            }
            Assert.Equal("gles3", EnvironmentReply(session, 10).GetProperty("analysisProfile").GetString());
            Assert.Equal("configuration", EnvironmentReply(session, 10).GetProperty("profileSource").GetString());
            Assert.False(EnvironmentReply(session, 12).GetProperty("changed").GetBoolean());
        }

        [Fact]
        public async Task AnalysisProfileExplicitIncludesSameVersionSwitchAndSymbolicRestorationAreClientIsolated()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-profile-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            string uri = new Uri(Path.Combine(root, "a.hlsl")).AbsoluteUri;
            const string text = "Shader \"Profile\" { SubShader { Pass { HLSLPROGRAM\n#if defined(SHADER_API_D3D11)\nfloat chosen;\n#else\nfloat chosen;\n#endif\nfloat f(){return chosen;}\nENDHLSL\n}}}";
            string initialize = JsonSerializer.Serialize(new { initializationOptions = new { includes = new { projectRoot = root }, workspaceIndex = (object?)null } });
            string definition = JsonSerializer.Serialize(new { textDocument = new { uri }, position = new { line = 6, character = 20 } });
            try
            {
                var a = await Run(Request(1, "initialize", initialize), Notify("initialized", "{}"), Open(uri, text, 7),
                    Request(2, "textDocument/definition", definition),
                    Request(3, "workspace/executeCommand", ProfileCommand(new[] { "vulkan" })),
                    Request(4, "textDocument/definition", definition),
                    Request(5, "workspace/executeCommand", ProfileCommand(new[] { "symbolic" })),
                    Request(6, "textDocument/definition", definition),
                    Request(7, "workspace/executeCommand", EnvironmentCommand()));
                var b = await Run(Request(1, "initialize", initialize), Notify("initialized", "{}"), Open(uri, text, 7), Request(2, "textDocument/definition", definition), Request(7, "workspace/executeCommand", EnvironmentCommand()));
                Assert.Equal(2, Assert.Single(EnvironmentReply(a, 2).EnumerateArray()).GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
                Assert.Equal(4, Assert.Single(EnvironmentReply(a, 4).EnumerateArray()).GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
                Assert.Equal(2, EnvironmentReply(a, 6).GetArrayLength());
                Assert.All(EnvironmentReply(a, 6).EnumerateArray(), location => Assert.Equal(uri, location.GetProperty("uri").GetString()));
                Assert.Empty(EnvironmentReply(a, 7).GetProperty("definedMacros").EnumerateObject());
                Assert.Equal("d3d11", EnvironmentReply(b, 7).GetProperty("analysisProfile").GetString());
                Assert.Equal(1, EnvironmentReply(b, 7).GetProperty("definedMacros").GetProperty("SHADER_API_D3D11").GetInt32());
                Assert.Equal(9, EnvironmentReply(b, 7).GetProperty("undefinedMacros").GetArrayLength());
                var publications = a.Messages.Where(m => m.TryGetProperty("method", out var method) && method.GetString() == "textDocument/publishDiagnostics").ToArray();
                Assert.True(publications.Length >= 3);
                Assert.All(publications, p => Assert.Equal(7, p.GetProperty("params").GetProperty("version").GetInt32()));
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
