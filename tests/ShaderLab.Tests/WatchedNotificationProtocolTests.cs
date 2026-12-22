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
        [InlineData("[]")]
        [InlineData("[{\"uri\":\"untitled:unknown\",\"type\":2}]")]
        [InlineData("[{\"uri\":\"not a URI\",\"type\":2}]")]
        [InlineData("[{\"uri\":\"file:///unknown.hlsl\",\"type\":99}]")]
        public async Task WatchedBatchPublishesUnionOnceAndUnknownNotificationsRescan(string fallbackChanges)
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-watch-protocol-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string shared = Path.Combine(root, "shared.hlsl"), other = Path.Combine(root, "other.hlsl");
                File.WriteAllText(shared, "float target;"); File.WriteAllText(other, "float target;");
                string first = new Uri(Path.Combine(root, "first.shader")).AbsoluteUri;
                string second = new Uri(Path.Combine(root, "second.shader")).AbsoluteUri;
                string unrelated = new Uri(Path.Combine(root, "other.shader")).AbsoluteUri;
                string Text(string include) => "Shader \"T\" { HLSLINCLUDE\n#include \"" + include + "\"\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat f(){return target;}\nENDHLSL\n} } }";
                string Event(string uri, int type) => "{\"uri\":\"" + uri + "\",\"type\":" + type + "}";
                var session = await Run(connection =>
                {
                    connection.Register("test/barrier", (parameters, cancellation) => Task.FromResult(default(JsonElement)));
                    connection.Register("test/mutate", (parameters, cancellation) =>
                    {
                        File.WriteAllText(shared, "int target;"); File.WriteAllText(other, "int target;");
                        return Task.FromResult(default(JsonElement));
                    });
                }, Request(1, "initialize", "{\"initializationOptions\":{\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(root) + "\"}}}"),
                    Notify("initialized", "{}"), Open(first, Text("shared.hlsl"), 1), Open(second, Text("shared.hlsl"), 1), Open(unrelated, Text("other.hlsl"), 1),
                    Request(2, "test/mutate", "{}"),
                    // Invalid trailing event must prevent any partial publication.
                    Notify("workspace/didChangeWatchedFiles", "{\"changes\":[" + Event(new Uri(shared).AbsoluteUri, 2) + ",{\"uri\":\"bad\",\"type\":\"bad\"}]}"),
                    Request(3, "test/barrier", "{}"),
                    Notify("workspace/didChangeWatchedFiles", "{\"changes\":[" + Event(new Uri(shared).AbsoluteUri, 2) + "," + Event(new Uri(shared).AbsoluteUri, 1) + "]}"),
                    Request(4, "test/barrier", "{}"),
                    Notify("workspace/didChangeWatchedFiles", "{\"changes\":" + fallbackChanges + "}"),
                    Request(5, "test/barrier", "{}"));
                int Index(int id) => session.Messages.FindIndex(m => m.TryGetProperty("id", out var value) && value.ValueKind == JsonValueKind.Number && value.GetInt32() == id);
                string[] Published(int after, int before) => session.Messages.Skip(Index(after) + 1).Take(Index(before) - Index(after) - 1)
                    .Where(m => m.TryGetProperty("method", out var method) && method.GetString() == "textDocument/publishDiagnostics")
                    .Select(m => m.GetProperty("params").GetProperty("uri").GetString()!).ToArray();
                Assert.Empty(Published(2, 3));
                Assert.Equal(new[] { first, second }, Published(3, 4));
                Assert.Equal(new[] { unrelated }, Published(4, 5));
                Assert.DoesNotContain("handler failed", session.Log);
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
