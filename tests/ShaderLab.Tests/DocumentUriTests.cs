using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.LanguageServer;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class DocumentUriTests
    {
        [Theory]
        [InlineData("file:///c%3A/a%20b.hlsl", "file:///c:/a%20b.hlsl")]
        [InlineData("file:///C%3a/a.hlsl", "file:///C:/a.hlsl")]
        [InlineData("file:///c:/a%3A.hlsl", "file:///c:/a%3A.hlsl")]
        [InlineData("file:///cc%3A/a.hlsl", "file:///cc%3A/a.hlsl")]
        [InlineData("file://server/c%3A/a.hlsl", "file://server/c%3A/a.hlsl")]
        [InlineData("untitled:c%3A/a.hlsl", "untitled:c%3A/a.hlsl")]
        [InlineData("file:///c", "file:///c")]
        public void NormalizesOnlyTheDriveOfWindowsFileUris(string uri, string expected)
        {
            Assert.Equal(OperatingSystem.IsWindows() ? expected : uri, DocumentUri.Normalize(uri));
        }

        // VS Code encodes the drive colon in every URI it sends.
        [Theory]
        [InlineData("rootUri")]
        [InlineData("workspaceFolders")]
        [InlineData("none")]
        public async Task ProjectAndIncludesResolveForUrisWithAnEncodedDrive(string workspace)
        {
            string root = Path.Combine(Path.GetTempPath(), "encoded-uri-" + Guid.NewGuid().ToString("N"));
            try
            {
                foreach (string directory in new[] { "Assets", "Packages", "ProjectSettings" }) { Directory.CreateDirectory(Path.Combine(root, directory)); }
                File.WriteAllText(Path.Combine(root, "Packages", "manifest.json"), "{\"dependencies\":{}}");
                File.WriteAllText(Path.Combine(root, "ProjectSettings", "ProjectVersion.txt"), "m_EditorVersion: 2099.9.9f1\n");
                string library = Path.Combine(root, "Assets", "library.hlsl");
                File.WriteAllText(library, "float helper(float x) { return x; }\n");
                string uri = Encoded(Path.Combine(root, "Assets", "entry.hlsl"));
                object[] folders = { new { uri = Encoded(root), name = "project" } };
                object initialize = workspace == "rootUri" ? new { rootUri = Encoded(root) }
                    : workspace == "workspaceFolders" ? new { workspaceFolders = folders } : new { };

                using var input = new MemoryStream();
                async Task Send(object message) { await MessageFraming.WriteAsync(input, JsonSerializer.SerializeToUtf8Bytes(message), default); }
                await Send(new { jsonrpc = "2.0", id = 1, method = "initialize", @params = initialize });
                await Send(new { jsonrpc = "2.0", method = "initialized", @params = new { } });
                await Send(new { jsonrpc = "2.0", method = "textDocument/didOpen", @params = new { textDocument = new { uri, languageId = "hlsl", version = 1, text = "#include \"Assets/library.hlsl\"\nfloat use() { return helper(1); }\n" } } });
                await Send(new { jsonrpc = "2.0", id = 2, method = "workspace/executeCommand", @params = new { command = "shaderlab.environmentStatus", arguments = new[] { uri } } });
                await Send(new { jsonrpc = "2.0", id = 3, method = "textDocument/definition", @params = new { textDocument = new { uri }, position = new { line = 1, character = 22 } } });
                await Send(new { jsonrpc = "2.0", id = 4, method = "textDocument/documentLink", @params = new { textDocument = new { uri } } });
                await Send(new { jsonrpc = "2.0", id = 5, method = "shutdown" });
                await Send(new { jsonrpc = "2.0", method = "exit" });
                input.Position = 0;

                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                using var output = new MemoryStream();
                var connection = new JsonRpcConnection(input, output, TextWriter.Null);
                _ = new LspServer(connection, TextWriter.Null);
                await connection.RunAsync(timeout.Token);

                output.Position = 0;
                var results = new Dictionary<int, JsonElement>();
                while (await MessageFraming.ReadAsync(output, timeout.Token) is byte[] body)
                {
                    using JsonDocument message = JsonDocument.Parse(body);
                    if (message.RootElement.TryGetProperty("result", out JsonElement result)) { results[message.RootElement.GetProperty("id").GetInt32()] = result.Clone(); }
                }
                Assert.Equal(root, results[2].GetProperty("projectRoot").GetString(), ignoreCase: OperatingSystem.IsWindows());
                Assert.Contains("library.hlsl", results[3].GetRawText());
                Assert.Equal(new Uri(library).AbsoluteUri, Assert.Single(results[4].EnumerateArray()).GetProperty("target").GetString(), ignoreCase: OperatingSystem.IsWindows());
            }
            finally { Directory.Delete(root, true); }
        }

        private static string Encoded(string path)
        {
            string uri = new Uri(path).AbsoluteUri;
            return OperatingSystem.IsWindows() ? uri.Replace(":/", "%3A/").Replace("file%3A/", "file:/") : uri;
        }
    }
}
