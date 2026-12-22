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
        private static string WatchSettings(string root, params string[] external) =>
            "{\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(root) + "\",\"includeDirectories\":[" +
            string.Join(",", external.Select(p => "\"" + JsonEncodedText.Encode(p) + "\"")) + "]}}";
        private static string WatchInitialize(string settings, bool dynamic, bool relative) =>
            "{\"rootUri\":\"file:///workspace\",\"capabilities\":{\"workspace\":{\"didChangeWatchedFiles\":{\"dynamicRegistration\":" + dynamic.ToString().ToLowerInvariant() +
            ",\"relativePatternSupport\":" + relative.ToString().ToLowerInvariant() + "}}},\"initializationOptions\":" + settings + "}";
        private static string WatchResponse(int id, bool success = true) => "{\"jsonrpc\":\"2.0\",\"id\":\"shaderlab-server-" + id + "\"," +
            (success ? "\"result\":null}" : "\"error\":{\"code\":-32603,\"message\":\"rejected\"}}");
        private static JsonElement[] WatchRequests(Session session) => session.Messages.Where(m => m.TryGetProperty("method", out var method) &&
            (method.GetString() == "client/registerCapability" || method.GetString() == "client/unregisterCapability")).ToArray();

        [Theory]
        [InlineData(true, true, 3)]
        [InlineData(true, false, 1)]
        [InlineData(false, true, 0)]
        public async Task WatcherCoverageUsesOnlyConfiguredRootsAndClientCapabilities(bool dynamic, bool relative, int count)
        {
            string root = Path.GetFullPath("watch-project"), external = Path.GetFullPath("watch-external");
            string settings = WatchSettings(root, external, external + Path.DirectorySeparatorChar, root);
            var session = await Run(Request(1, "initialize", WatchInitialize(settings, dynamic, relative)), Notify("initialized", "{}"),
                dynamic ? WatchResponse(1) : Request(2, "workspace/executeCommand", "{\"command\":\"shaderlab.rescanDependencies\"}"),
                Notify("workspace/didChangeConfiguration", "{\"settings\":{\"unrelated\":true}}"),
                Notify("workspace/didChangeConfiguration", "{\"settings\":" + settings + "}"));
            var calls = WatchRequests(session);
            if (!dynamic) { Assert.Empty(calls); Assert.Contains("does not support dynamic", session.Log); return; }
            var watchers = Assert.Single(calls).GetProperty("params").GetProperty("registrations")[0].GetProperty("registerOptions").GetProperty("watchers");
            Assert.Equal(count, watchers.GetArrayLength()); Assert.Equal(JsonValueKind.String, watchers[0].GetProperty("globPattern").ValueKind);
            if (relative)
            {
                var roots = watchers.EnumerateArray().Skip(1).Select(w => w.GetProperty("globPattern").GetProperty("baseUri").GetString()).ToArray();
                Assert.Contains(new Uri(root).AbsoluteUri, roots); Assert.Contains(new Uri(external).AbsoluteUri, roots);
            }
            else { Assert.Contains("External roots require shaderlab.rescanDependencies", session.Log); }
        }

        [Fact]
        public async Task WatcherPendingResponsesReconcileLatestRootsWithoutAccumulatingRequests()
        {
            string a = Path.GetFullPath("watch-a"), b = Path.GetFullPath("watch-b"), c = Path.GetFullPath("watch-c");
            var session = await Run(Request(1, "initialize", WatchInitialize(WatchSettings(a), true, true)), Notify("initialized", "{}"),
                Notify("workspace/didChangeConfiguration", "{\"settings\":" + WatchSettings(b) + "}"),
                Notify("workspace/didChangeConfiguration", "{\"settings\":" + WatchSettings(c) + "}"), WatchResponse(1), WatchResponse(2), WatchResponse(3),
                Notify("workspace/didChangeConfiguration", "{\"settings\":{\"diagnostics\":false}}"));
            var calls = WatchRequests(session); Assert.Equal(3, calls.Length);
            Assert.Equal("client/unregisterCapability", calls[1].GetProperty("method").GetString());
            Assert.Equal("shaderlab-files-1", calls[1].GetProperty("params").GetProperty("unregisterations")[0].GetProperty("id").GetString());
            var watchers = calls[2].GetProperty("params").GetProperty("registrations")[0].GetProperty("registerOptions").GetProperty("watchers");
            Assert.Equal(new Uri(c).AbsoluteUri, watchers[1].GetProperty("globPattern").GetProperty("baseUri").GetString());
            Assert.DoesNotContain("handler failed", session.Log);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task WatcherRejectionsDoNotLoopAndLogExplicitRecovery(bool unregister)
        {
            string a = Path.GetFullPath("watch-a"), b = Path.GetFullPath("watch-b");
            var session = await Run(Request(1, "initialize", WatchInitialize(WatchSettings(a), true, true)), Notify("initialized", "{}"), WatchResponse(1, unregister),
                Notify("workspace/didChangeConfiguration", "{\"settings\":" + WatchSettings(b) + "}"), WatchResponse(2, false),
                Notify("workspace/didChangeConfiguration", "{\"settings\":{\"unrelated\":true}}"));
            Assert.Equal(2, WatchRequests(session).Length); Assert.Contains("shaderlab.rescanDependencies", session.Log);
            Assert.DoesNotContain("handler failed", session.Log);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task WatcherLateResponseAfterShutdownCannotReconcileChangedRoots(bool registration)
        {
            string a = Path.GetFullPath("watch-a"), b = Path.GetFullPath("watch-b");
            var frames = new System.Collections.Generic.List<string>
            {
                Request(1, "initialize", WatchInitialize(WatchSettings(a), true, true)), Notify("initialized", "{}")
            };
            if (!registration) { frames.Add(WatchResponse(1)); }
            frames.Add(Notify("workspace/didChangeConfiguration", "{\"settings\":" + WatchSettings(b) + "}"));
            frames.Add(Request(2, "shutdown", "null"));
            frames.Add(WatchResponse(registration ? 1 : 2));
            var session = await Run(frames.ToArray());
            Assert.Equal(registration ? 1 : 2, WatchRequests(session).Length);
            int shutdown = session.Messages.FindIndex(m => m.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.GetInt32() == 2);
            Assert.True(shutdown >= 0);
            Assert.Empty(session.Messages.Skip(shutdown + 1));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task WatcherUncertainRegistrationMustBeCleanedBeforeAnyNewId(bool cleanup)
        {
            string a = Path.GetFullPath("watch-a"), b = Path.GetFullPath("watch-b"), c = Path.GetFullPath("watch-c");
            var frames = new System.Collections.Generic.List<string>
            {
                Request(1, "initialize", WatchInitialize(WatchSettings(a), true, true)), Notify("initialized", "{}"), WatchResponse(1, false),
                Notify("workspace/didChangeConfiguration", "{\"settings\":" + WatchSettings(a) + "}"),
                Notify("workspace/didChangeConfiguration", "{\"settings\":" + WatchSettings(b) + "}"), WatchResponse(2, cleanup)
            };
            if (cleanup) { frames.Add(WatchResponse(3)); }
            else
            {
                frames.Add(Notify("workspace/didChangeConfiguration", "{\"settings\":" + WatchSettings(b) + "}"));
                frames.Add(Notify("workspace/didChangeConfiguration", "{\"settings\":" + WatchSettings(c) + "}"));
                frames.Add(WatchResponse(3, false));
                frames.Add(Notify("workspace/didChangeConfiguration", "{\"settings\":" + WatchSettings(c) + "}"));
            }
            var session = await Run(frames.ToArray());
            var calls = WatchRequests(session); Assert.Equal(3, calls.Length);
            Assert.Equal("client/unregisterCapability", calls[1].GetProperty("method").GetString());
            Assert.Equal("shaderlab-files-1", calls[1].GetProperty("params").GetProperty("unregisterations")[0].GetProperty("id").GetString());
            if (cleanup)
            {
                Assert.Equal("client/registerCapability", calls[2].GetProperty("method").GetString());
                Assert.Equal("shaderlab-files-2", calls[2].GetProperty("params").GetProperty("registrations")[0].GetProperty("id").GetString());
            }
            else
            {
                Assert.Equal("client/unregisterCapability", calls[2].GetProperty("method").GetString());
                Assert.Equal("shaderlab-files-1", calls[2].GetProperty("params").GetProperty("unregisterations")[0].GetProperty("id").GetString());
                Assert.Contains("new registration blocked", session.Log);
            }
            Assert.Contains("application state is uncertain", session.Log);
            Assert.DoesNotContain("handler failed", session.Log);
        }

        [Fact]
        public async Task WatcherRootLimitDoesNotLimitSemanticConfiguration()
        {
            string root = Path.GetFullPath("watch-project");
            var session = await Run(Request(1, "initialize", WatchInitialize(WatchSettings(root, Enumerable.Range(0, 70).Select(i => Path.GetFullPath("external-" + i)).ToArray()), true, true)),
                Notify("initialized", "{}"), WatchResponse(1));
            Assert.Equal(65, Assert.Single(WatchRequests(session)).GetProperty("params").GetProperty("registrations")[0].GetProperty("registerOptions").GetProperty("watchers").GetArrayLength());
            Assert.Contains("omitted roots require shaderlab.rescanDependencies", session.Log);
        }

        [Theory]
        [InlineData("{\"command\":\"other\"}")]
        [InlineData("{\"command\":\"shaderlab.rescanDependencies\",\"arguments\":[1]}")]
        [InlineData("{\"command\":\"shaderlab.rescanDependencies\",\"arguments\":null}")]
        public async Task RescanCommandRejectsUnknownCommandsAndArguments(string parameters)
        {
            var session = await Run(Request(1, "initialize", "{}"), Notify("initialized", "{}"), Request(2, "workspace/executeCommand", parameters));
            Assert.Equal(-32602, session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.GetInt32() == 2).GetProperty("error").GetProperty("code").GetInt32());
        }

        [Fact]
        public async Task RescanCommandRefreshesExternalSavedDependenciesWithoutHostEditsOrFakeEvents()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-rescan-" + Guid.NewGuid().ToString("N"));
            string project = Path.Combine(root, "project"), external = Path.Combine(root, "external");
            Directory.CreateDirectory(project); Directory.CreateDirectory(external);
            try
            {
                string header = Path.Combine(external, "shared.hlsl"); File.WriteAllText(header, "float target;");
                string uri = new Uri(Path.Combine(project, "main.shader")).AbsoluteUri;
                string text = "Shader \"T\" { HLSLINCLUDE\n#include <shared.hlsl>\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat f(){return target;}\nENDHLSL\n} } }";
                string command = "{\"command\":\"shaderlab.rescanDependencies\",\"arguments\":[]}";
                string definition = "{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":4,\"character\":18}}";
                var session = await Run(connection =>
                {
                    connection.Register("test/modify", (p, t) => { File.WriteAllText(header, "\nint target;"); return Task.FromResult(default(JsonElement)); });
                    connection.Register("test/delete", (p, t) => { File.Delete(header); return Task.FromResult(default(JsonElement)); });
                    connection.Register("test/recreate", (p, t) => { File.WriteAllText(header, "\n\nfloat target;"); return Task.FromResult(default(JsonElement)); });
                }, Request(1, "initialize", WatchInitialize(WatchSettings(project, external), false, false)), Notify("initialized", "{}"), Open(uri, text, 1),
                    Request(2, "workspace/executeCommand", command), Request(3, "test/modify", "{}"), Request(4, "workspace/executeCommand", command), Request(5, "textDocument/definition", definition),
                    Request(6, "test/delete", "{}"), Request(7, "workspace/executeCommand", command), Request(8, "textDocument/definition", definition),
                    Request(9, "test/recreate", "{}"), Request(10, "workspace/executeCommand", command), Request(11, "textDocument/definition", definition), Request(12, "workspace/executeCommand", command));
                JsonElement Result(int n) => session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.GetInt32() == n).GetProperty("result");
                Assert.Contains("shaderlab.rescanDependencies", Result(1).GetProperty("capabilities").GetProperty("executeCommandProvider").GetProperty("commands").EnumerateArray().Select(v => v.GetString()));
                Assert.Equal(0, Result(2).GetProperty("publishedDocuments").GetInt32()); Assert.Equal(0, Result(12).GetProperty("publishedDocuments").GetInt32());
                foreach (int id in new[] { 4, 7, 10 }) { Assert.Equal(1, Result(id).GetProperty("publishedDocuments").GetInt32()); }
                Assert.Equal(1, Assert.Single(Result(5).EnumerateArray()).GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
                Assert.Empty(Result(8).EnumerateArray());
                Assert.Equal(2, Assert.Single(Result(11).EnumerateArray()).GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
                var reports = session.Messages.Where(m => m.TryGetProperty("method", out var method) && method.GetString() == "textDocument/publishDiagnostics").ToArray();
                Assert.Equal(4, reports.Length); Assert.All(reports, m => Assert.Equal(1, m.GetProperty("params").GetProperty("version").GetInt32()));
                Assert.DoesNotContain("handler failed", session.Log);
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
