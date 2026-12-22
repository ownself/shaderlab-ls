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
        [InlineData(false)]
        [InlineData(true)]
        public async Task IncludeDefinitionRespectsAutoForeignOwnershipAndExplicitConfiguration(bool explicitMode)
        {
            string root = Path.Combine(Path.GetTempPath(), "include-owner-" + Guid.NewGuid().ToString("N"));
            string owner = Path.Combine(root, "owner"), foreign = Path.Combine(root, "foreign");
            foreach (string project in new[] { owner, foreign })
            {
                foreach (string dir in new[] { "Assets", "Packages", "ProjectSettings" }) { Directory.CreateDirectory(Path.Combine(project, dir)); }
                File.WriteAllText(Path.Combine(project, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 2022.3.17f1\n");
            }
            try
            {
                File.WriteAllText(Path.Combine(owner, "Assets", "header.hlsl"), "float owner;");
                string uri = new Uri(Path.Combine(foreign, "Assets", "host.shader")).AbsoluteUri;
                string text = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n#include \"Assets/header.hlsl\"\nENDHLSL\n} } }";
                object includes = explicitMode ? new { projectRoot = owner } : (object)"auto";
                var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { rootUri = new Uri(owner).AbsoluteUri, initializationOptions = new { includes, diagnostics = false } })),
                    Notify("initialized", "{}"), Open(uri, text, 1),
                    Request(2, "textDocument/definition", JsonSerializer.Serialize(new { textDocument = new { uri }, position = new { line = 1, character = 12 } })),
                    Request(3, "shutdown", "null"), Notify("exit"));
                var result = session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 2).GetProperty("result");
                Assert.Equal(explicitMode ? 1 : 0, result.GetArrayLength());
                if (explicitMode) { Assert.Equal(new Uri(Path.Combine(owner, "Assets", "header.hlsl")).AbsoluteUri, result[0].GetProperty("uri").GetString()); }
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
