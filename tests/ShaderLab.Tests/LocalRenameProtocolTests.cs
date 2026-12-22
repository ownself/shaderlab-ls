using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.LanguageServer;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Text;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class LocalRenameProtocolTests
    {
        [Fact]
        public async Task PrepareAndVersionedProposalUseExactOriginalUtf16AndDoNotApplyEdits()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var input = new OrderedDispatchProtocolTests.Wire(); using var output = new OrderedDispatchProtocolTests.Wire();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null); var server = new LspServer(connection, TextWriter.Null);
            string text = LocalRenameProviderTests.Shader("float f(float value){float local=value; return local+value;}");
            const string uri = "file:///rename.shader";
            var snapshot = new TextSnapshot(text, 37); var position = snapshot.GetPosition(text.IndexOf("value", StringComparison.Ordinal));
            int id = 0;
            async Task Send(string method, object parameters, int? request = null)
            {
                string json = request.HasValue ? JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters, id = request.Value }) :
                    JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters });
                await MessageFraming.WriteAsync(input, Encoding.UTF8.GetBytes(json), timeout.Token);
            }
            async Task<JsonElement> Request(string method, object parameters)
            {
                int request = ++id; await Send(method, parameters, request);
                while (true)
                {
                    using var document = JsonDocument.Parse((await MessageFraming.ReadAsync(output, timeout.Token))!);
                    if (document.RootElement.TryGetProperty("id", out var found) && found.GetInt32() == request) { return document.RootElement.Clone(); }
                }
            }
            object Query(string name = "renamed") => new { textDocument = new { uri }, position = new { line = position.Line, character = position.Character }, newName = name };
            Task run = connection.RunAsync(timeout.Token);
            try
            {
                var initialized = (await Request("initialize", new { })).GetProperty("result");
                Assert.True(initialized.GetProperty("capabilities").GetProperty("renameProvider").GetProperty("prepareProvider").GetBoolean());
                await Send("initialized", new { });
                await Send("textDocument/didOpen", new { textDocument = new { uri, languageId = "shaderlab", version = 37, text } });
                var prepare = (await Request("textDocument/prepareRename", Query())).GetProperty("result");
                Assert.Equal("value", prepare.GetProperty("placeholder").GetString());
                Assert.Equal(position.Character, prepare.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
                var edit = (await Request("textDocument/rename", Query())).GetProperty("result");
                Assert.False(edit.TryGetProperty("changes", out _));
                var documents = edit.GetProperty("documentChanges"); Assert.Equal(1, documents.GetArrayLength());
                Assert.Equal(uri, documents[0].GetProperty("textDocument").GetProperty("uri").GetString());
                Assert.Equal(37, documents[0].GetProperty("textDocument").GetProperty("version").GetInt32());
                var edits = documents[0].GetProperty("edits"); Assert.Equal(3, edits.GetArrayLength());
                foreach (var item in edits.EnumerateArray())
                {
                    var range = item.GetProperty("range");
                    int Offset(string end) => snapshot.GetOffset(new TextPosition(range.GetProperty(end).GetProperty("line").GetInt32(), range.GetProperty(end).GetProperty("character").GetInt32()));
                    Assert.Equal("value", text.Substring(Offset("start"), Offset("end") - Offset("start")));
                    Assert.Equal("renamed", item.GetProperty("newText").GetString());
                }
                Assert.Equal(text, server.Documents.Get(uri)!.Snapshot.Text);
                foreach (string name in new[] { "local", "return", "float4", "value", "a b" })
                { Assert.Equal(-32602, (await Request("textDocument/rename", Query(name))).GetProperty("error").GetProperty("code").GetInt32()); }
                foreach (var item in LocalRenameProviderTests.ReservedObjectNames())
                {
                    string name = (string)item[0];
                    var refusal = await Request("textDocument/rename", Query(name));
                    Assert.Equal(-32602, refusal.GetProperty("error").GetProperty("code").GetInt32());
                    Assert.False(refusal.TryGetProperty("result", out _));
                    Assert.Equal(text, server.Documents.Get(uri)!.Snapshot.Text);
                }
                // Rejections must not poison a later ordinary proposal.
                Assert.True((await Request("textDocument/rename", Query("validReplacement"))).TryGetProperty("result", out _));
                string unsafeText = text.Replace("float f", "#define value other\nfloat f", StringComparison.Ordinal);
                await Send("textDocument/didChange", new { textDocument = new { uri, version = 38 }, contentChanges = new[] { new { text = unsafeText } } });
                Assert.Equal(JsonValueKind.Null, (await Request("textDocument/prepareRename", Query())).GetProperty("result").ValueKind);
                Assert.Equal(-32602, (await Request("textDocument/rename", Query())).GetProperty("error").GetProperty("code").GetInt32());
            }
            finally { input.Complete(); await run.WaitAsync(timeout.Token); }
        }
    }
}
