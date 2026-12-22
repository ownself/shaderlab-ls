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
        private static string CreateUnityFixture(string parent, string name)
        {
            string root = Path.Combine(parent, name);
            Directory.CreateDirectory(Path.Combine(root, "Assets")); Directory.CreateDirectory(Path.Combine(root, "Packages"));
            Directory.CreateDirectory(Path.Combine(root, "ProjectSettings"));
            File.WriteAllText(Path.Combine(root, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 2022.3.17f1\n");
            return root;
        }
        private static string EnvironmentCommand(string? uri = null) => JsonSerializer.Serialize(new
        { command = "shaderlab.environmentStatus", arguments = uri == null ? Array.Empty<string>() : new[] { uri } });
        private static JsonElement EnvironmentReply(Session session, int id) => session.Messages.Single(m =>
            m.TryGetProperty("id", out var value) && value.ValueKind == JsonValueKind.Number && value.GetInt32() == id).GetProperty("result");

        [Fact]
        public async Task UnityEnvironmentExecutableCandidateWatchesDirectoryNotFile()
        {
            string parent = Path.Combine(Path.GetTempPath(), "shaderlab-env-exe-watch-" + Guid.NewGuid().ToString("N"));
            string root = CreateUnityFixture(parent, "project");
            string executable = Path.Combine(parent, "WindowsEditor", "Unity.exe");
            try
            {
                var session = await Run(Request(1, "initialize", WatchInitialize("{}", true, true).Replace("file:///workspace", new Uri(root).AbsoluteUri, StringComparison.Ordinal)),
                    Notify("initialized", "{}"), WatchResponse(1),
                    Notify("workspace/didChangeConfiguration", JsonSerializer.Serialize(new { settings = new { unity = new { editorPaths = new[] { executable } } } })),
                    WatchResponse(2), WatchResponse(3), Request(2, "workspace/executeCommand", EnvironmentCommand()));
                string registrations = string.Join("\n", session.Messages.Where(m => m.TryGetProperty("method", out var method) && method.GetString() == "client/registerCapability").Select(m => m.GetRawText()));
                Assert.Contains(new Uri(Path.GetDirectoryName(executable)!).AbsoluteUri, registrations, StringComparison.Ordinal);
                Assert.DoesNotContain(new Uri(executable).AbsoluteUri, registrations, StringComparison.Ordinal);
            }
            finally { Directory.Delete(parent, true); }
        }

        [Fact]
        public async Task UnityEnvironmentWorkspaceFoldersRejectsForeignIncludesButKeepsBaseFeatures()
        {
            string parent = Path.Combine(Path.GetTempPath(), "shaderlab-env-protocol-" + Guid.NewGuid().ToString("N"));
            string a = CreateUnityFixture(parent, "a"), b = CreateUnityFixture(parent, "b");
            try
            {
                string foreign = new Uri(Path.Combine(b, "Assets", "b.shader")).AbsoluteUri;
                File.WriteAllText(Path.Combine(b, "Assets", "shared.hlsl"), "float foreignValue;");
                var session = await Run(Request(1, "initialize", JsonSerializer.Serialize(new { workspaceFolders = new[] { new { uri = new Uri(a).AbsoluteUri, name = "a" } } })),
                    Notify("initialized", "{}"), Open(foreign, "Shader \"Foreign\" {SubShader {Pass {HLSLPROGRAM\n#include \"shared.hlsl\"\nfloat f(){return foreignValue;}\nENDHLSL\n}}}", 1),
                    Request(2, "workspace/executeCommand", EnvironmentCommand(foreign)),
                    Request(3, "textDocument/documentSymbol", JsonSerializer.Serialize(new { textDocument = new { uri = foreign } })),
                    Request(4, "textDocument/definition", JsonSerializer.Serialize(new { textDocument = new { uri = foreign }, position = new { line = 2, character = 20 } })));
                JsonElement status = EnvironmentReply(session, 2);
                Assert.Equal(a, status.GetProperty("projectRoot").GetString()); Assert.True(status.GetProperty("foreignProject").GetBoolean());
                Assert.Contains(status.GetProperty("reasons").EnumerateArray(), r => r.GetString()!.Contains("refused", StringComparison.Ordinal));
                Assert.NotEmpty(EnvironmentReply(session, 3).EnumerateArray());
                Assert.Empty(EnvironmentReply(session, 4).EnumerateArray());
            }
            finally { Directory.Delete(parent, true); }
        }

        [Fact]
        public async Task UnityEnvironmentContentFreshnessWatchRescanAndMarkerMembershipRepublishSameDocumentVersion()
        {
            string parent = Path.Combine(Path.GetTempPath(), "shaderlab-env-refresh-" + Guid.NewGuid().ToString("N"));
            string root = CreateUnityFixture(parent, "project"), versionFile = Path.Combine(root, "ProjectSettings", "ProjectVersion.txt");
            string uri = new Uri(Path.Combine(root, "Assets", "a.shader")).AbsoluteUri;
            DateTime stamp = File.GetLastWriteTimeUtc(versionFile);
            try
            {
                var session = await Run(connection => connection.Register("fixture/edit", (parameters, token) =>
                {
                    switch (parameters.GetProperty("step").GetInt32())
                    {
                        case 1: File.WriteAllText(versionFile, "m_EditorVersion: 2022.3.18f1\n"); File.SetLastWriteTimeUtc(versionFile, stamp); break;
                        case 2: Directory.Delete(Path.Combine(root, "Packages")); break;
                        case 3: Directory.CreateDirectory(Path.Combine(root, "Packages")); break;
                        case 4: File.WriteAllText(versionFile, "m_EditorVersion: 2022.3.19f1\n"); File.SetLastWriteTimeUtc(versionFile, stamp); break;
                    }
                    return Task.FromResult(default(JsonElement));
                }), Request(1, "initialize", JsonSerializer.Serialize(new { rootUri = new Uri(root).AbsoluteUri })), Notify("initialized", "{}"),
                    Open(uri, "Shader \"A\" {}", 7), Request(10, "fixture/edit", "{\"step\":1}"),
                    Request(2, "workspace/executeCommand", EnvironmentCommand()),
                    Notify("workspace/didChangeWatchedFiles", JsonSerializer.Serialize(new { changes = new[] { new { uri = new Uri(versionFile).AbsoluteUri, type = 2 } } })),
                    Request(11, "fixture/edit", "{\"step\":2}"),
                    Notify("workspace/didChangeWatchedFiles", JsonSerializer.Serialize(new { changes = new[] { new { uri = new Uri(Path.Combine(root, "Packages")).AbsoluteUri, type = 3 } } })), Request(3, "workspace/executeCommand", EnvironmentCommand()),
                    Request(12, "fixture/edit", "{\"step\":3}"),
                    Notify("workspace/didChangeWatchedFiles", JsonSerializer.Serialize(new { changes = new[] { new { uri = new Uri(Path.Combine(root, "Packages")).AbsoluteUri, type = 1 } } })), Request(4, "workspace/executeCommand", EnvironmentCommand()),
                    Request(13, "fixture/edit", "{\"step\":4}"), Request(5, "workspace/executeCommand", "{\"command\":\"shaderlab.rescanDependencies\",\"arguments\":[]}"),
                    Request(6, "workspace/executeCommand", EnvironmentCommand()));
                Assert.Equal("2022.3.18f1", EnvironmentReply(session, 2).GetProperty("version").GetString());
                Assert.Equal(JsonValueKind.Null, EnvironmentReply(session, 3).GetProperty("projectRoot").ValueKind);
                Assert.Equal(root, EnvironmentReply(session, 4).GetProperty("projectRoot").GetString());
                Assert.Equal("2022.3.19f1", EnvironmentReply(session, 6).GetProperty("version").GetString());
                Assert.True(EnvironmentReply(session, 5).GetProperty("publishedDocuments").GetInt32() >= 1);
                var publications = session.Messages.Where(m => m.TryGetProperty("method", out var method) && method.GetString() == "textDocument/publishDiagnostics").ToArray();
                Assert.True(publications.Length >= 3);
                Assert.All(publications, p => { Assert.Equal(uri, p.GetProperty("params").GetProperty("uri").GetString()); Assert.Equal(7, p.GetProperty("params").GetProperty("version").GetInt32()); });
            }
            finally { Directory.Delete(parent, true); }
        }

        [Fact]
        public async Task UnityEnvironmentInvalidEditorPathsRetainConfigurationAndModesReconcileWatchers()
        {
            string parent = Path.Combine(Path.GetTempPath(), "shaderlab-env-modes-" + Guid.NewGuid().ToString("N"));
            string root = CreateUnityFixture(parent, "project"), external = Path.Combine(parent, "explicit");
            try
            {
                var session = await Run(Request(1, "initialize", WatchInitialize("{}", true, true).Replace("file:///workspace", new Uri(root).AbsoluteUri, StringComparison.Ordinal)),
                    Notify("initialized", "{}"), WatchResponse(1),
                    Notify("workspace/didChangeConfiguration", "{\"settings\":{\"includes\":null,\"unity\":{\"editorPaths\":[\"relative\"]}}}"),
                    Request(2, "workspace/executeCommand", EnvironmentCommand()),
                    Notify("workspace/didChangeConfiguration", "{\"settings\":{\"includes\":null}}"), WatchResponse(2), WatchResponse(3),
                    Request(3, "workspace/executeCommand", EnvironmentCommand()),
                    Notify("workspace/didChangeConfiguration", "{\"settings\":" + WatchSettings(external) + "}"), WatchResponse(4), WatchResponse(5),
                    Request(4, "workspace/executeCommand", EnvironmentCommand()),
                    Notify("workspace/didChangeConfiguration", "{\"settings\":{\"includes\":\"auto\"}}"), WatchResponse(6), WatchResponse(7),
                    Request(5, "workspace/executeCommand", EnvironmentCommand()));
                Assert.Equal("auto", EnvironmentReply(session, 2).GetProperty("mode").GetString());
                Assert.True(EnvironmentReply(session, 3).GetProperty("disabled").GetBoolean());
                Assert.Equal(external, EnvironmentReply(session, 4).GetProperty("projectRoot").GetString());
                Assert.Equal(root, EnvironmentReply(session, 5).GetProperty("projectRoot").GetString());
                var calls = WatchRequests(session); Assert.Equal(7, calls.Length);
                var registrations = calls.Where(m => m.GetProperty("method").GetString() == "client/registerCapability").ToArray();
                Assert.Equal(4, registrations.Length);
                foreach (var registration in new[] { registrations[0], registrations[3] })
                {
                    var patterns = registration.GetProperty("params").GetProperty("registrations")[0].GetProperty("registerOptions").GetProperty("watchers").EnumerateArray()
                        .Select(w => w.GetProperty("globPattern")).Where(p => p.ValueKind == JsonValueKind.Object).Select(p => p.GetProperty("pattern").GetString()).ToArray();
                    foreach (string marker in new[] { "Assets", "Packages", "ProjectSettings" }) { Assert.Contains(marker, patterns); }
                }
                Assert.Equal(1, registrations[1].GetProperty("params").GetProperty("registrations")[0].GetProperty("registerOptions").GetProperty("watchers").GetArrayLength());
                Assert.Contains("Invalid ShaderLab settings", session.Log); Assert.DoesNotContain("handler failed", session.Log);
            }
            finally { Directory.Delete(parent, true); }
        }
    }
}
