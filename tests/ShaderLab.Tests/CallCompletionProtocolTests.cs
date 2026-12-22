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
        public async Task SharedCallCompletionOverlayChangesLabelsUnknownAndRestores()
        {
            string root = Path.Combine(Path.GetTempPath(), "call-completion-overlay-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "calls.hlsl");
                string declarations = "struct S {float field; int fields;};\nS make();\n";
                File.WriteAllText(header, declarations);
                string dependency = new Uri(header).AbsoluteUri, uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
                string text = "Shader \"T\" {\nHLSLINCLUDE\n#include \"calls.hlsl\"\nfloat use(){return make().field;}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
                string position = "{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":3,\"character\":26}}";
                var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(root) + "\"}}}"), Notify("initialized", "{}"),
                    Open(uri, text, 1), Request(2, "textDocument/completion", position),
                    Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"" + dependency + "\",\"languageId\":\"hlsl\",\"version\":1,\"text\":\"" + JsonEncodedText.Encode(declarations.Replace("fields", "fieldNew", StringComparison.Ordinal)) + "\"}}"), Request(3, "textDocument/completion", position),
                    ConditionalCallChange(dependency, declarations.Replace("S make", "Missing make", StringComparison.Ordinal), 2), Request(4, "textDocument/completion", position),
                    Notify("textDocument/didClose", "{\"textDocument\":{\"uri\":\"" + dependency + "\"}}"), Request(5, "textDocument/completion", position));
                foreach (int id in new[] { 2, 5 })
                { Assert.Equal(new[] { "field", "fields" }, ConditionalCallResult(session, id).EnumerateArray().Select(i => i.GetProperty("label").GetString()).OrderBy(n => n).ToArray()); }
                Assert.Equal(new[] { "field", "fieldNew" }, ConditionalCallResult(session, 3).EnumerateArray().Select(i => i.GetProperty("label").GetString()).OrderBy(n => n, StringComparer.Ordinal).ToArray());
                Assert.Empty(ConditionalCallResult(session, 4).EnumerateArray());
                Assert.Equal(1, session.Server.Documents.Get(uri)!.Snapshot.Version);
                Assert.Equal(text, session.Server.Documents.Get(uri)!.Snapshot.Text);
                AssertConditionalCallProtocolHealthy(session, 5);
            }
            finally { Directory.Delete(root, true); }
        }
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task CompleteCallProtocolPublishesSiblingsAndRestoresAfterUnknownEdit(bool shader)
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), shader ? "call-completion.shader" : "call-completion.hlsl")).AbsoluteUri;
            string body = "struct S {float field; int fields;};\nS make(float x);\nfloat use(){return make(1).field;}";
            string accepted = shader ? "Shader \"T\" {\nSubShader { Pass { HLSLPROGRAM\n" + body + "\nENDHLSL\n} } }" : body;
            int line = shader ? 4 : 2;
            string position = "{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":" + line + ",\"character\":27}}";
            var session = await Run(Request(1, "initialize", "{}"), Notify("initialized", "{}"),
                Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"" + uri + "\",\"languageId\":\"" + (shader ? "shaderlab" : "hlsl") + "\",\"version\":1,\"text\":\"" + JsonEncodedText.Encode(accepted) + "\"}}"), Request(2, "textDocument/completion", position),
                ConditionalCallChange(uri, accepted.Replace("S make", "Missing make", StringComparison.Ordinal), 2), Request(3, "textDocument/completion", position),
                ConditionalCallChange(uri, accepted, 3), Request(4, "textDocument/completion", position));
            foreach (int id in new[] { 2, 4 })
            {
                var items = ConditionalCallResult(session, id).EnumerateArray().ToArray();
                Assert.Equal(new[] { "field", "fields" }, items.Select(i => i.GetProperty("label").GetString()).OrderBy(n => n).ToArray());
            }
            Assert.Empty(ConditionalCallResult(session, 3).EnumerateArray());
            Assert.Equal(accepted, session.Server.Documents.Get(uri)!.Snapshot.Text);
            AssertConditionalCallProtocolHealthy(session, 4);
        }
    }
}
