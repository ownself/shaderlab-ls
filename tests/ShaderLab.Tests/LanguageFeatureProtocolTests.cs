using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed partial class LspServerTests
    {
        [Fact]
        public async Task FeaturesRoundTripAndDiagnosticsClearAfterRepairAndClose()
        {
            Session session = await Run(Request(1, "initialize", "{}"), Notify("initialized", "{}"),
                Open("file:///test.shader", "Shader \"T\" { SubShader { Pass { Cull Back } }", 1),
                Request(2, "textDocument/documentSymbol", "{\"textDocument\":{\"uri\":\"file:///test.shader\"}}"),
                Request(3, "textDocument/hover", At(0, 33)),
                Request(4, "textDocument/completion", At(0, 31)),
                ChangeText("Shader \"T\" { SubShader { Pass { Cull Back } } }", 2),
                Notify("textDocument/didClose", "{\"textDocument\":{\"uri\":\"file:///test.shader\"}}"),
                Request(5, "textDocument/hover", At(0, 31)));
            JsonElement[] publications = session.Messages.Where(m => m.TryGetProperty("method", out _)).Select(m => m.GetProperty("params")).ToArray();
            Assert.Equal(3, publications.Length);
            Assert.NotEmpty(publications[0].GetProperty("diagnostics").EnumerateArray());
            Assert.Equal(1, publications[0].GetProperty("version").GetInt32());
            Assert.Equal(2, publications[1].GetProperty("version").GetInt32());
            Assert.Equal(0, publications[1].GetProperty("diagnostics").GetArrayLength());
            Assert.Equal(0, publications[2].GetProperty("diagnostics").GetArrayLength());
            JsonElement[] responses = session.Messages.Where(m => m.TryGetProperty("id", out _)).ToArray();
            Assert.Equal("Shader \"T\"", responses[1].GetProperty("result")[0].GetProperty("name").GetString());
            Assert.Contains("culled", responses[2].GetProperty("result").GetProperty("contents").GetProperty("value").GetString());
            Assert.True(responses[3].GetProperty("result").GetArrayLength() > 0);
            Assert.Equal(-32602, Error(responses[4]));
        }

        [Fact]
        public async Task ConfigurationIsAtomicAndCanDisableAndReenableDiagnostics()
        {
            Session session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"logLevel\":\"info\"}}"), Notify("initialized", "{}"),
                Open("file:///test.shader", "Shader", 1),
                Notify("workspace/didChangeConfiguration", "{\"settings\":{\"shaderlab\":{\"diagnostics\":false}}}"),
                Notify("workspace/didChangeConfiguration", "{\"settings\":{\"shaderlab\":{\"diagnostics\":true,\"logLevel\":42}}}"),
                ChangeText("Shader", 2),
                Notify("workspace/didChangeConfiguration", "{\"settings\":{\"shaderlab\":{\"diagnostics\":true}}}"));
            JsonElement[] reports = session.Messages.Where(m => m.TryGetProperty("method", out _)).Select(m => m.GetProperty("params")).ToArray();
            Assert.Equal(4, reports.Length);
            Assert.True(reports[0].GetProperty("diagnostics").GetArrayLength() > 0);
            Assert.Equal(0, reports[1].GetProperty("diagnostics").GetArrayLength());
            Assert.Equal(0, reports[2].GetProperty("diagnostics").GetArrayLength());
            Assert.True(reports[3].GetProperty("diagnostics").GetArrayLength() > 0);
            Assert.Contains("Previous settings retained", session.Log);
        }

        [Fact]
        public async Task BadPositionsReturnInvalidParamsAndInvalidInitializationOptionsAreNonfatal()
        {
            Session session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"diagnostics\":\"bad\"}}"), Notify("initialized", "{}"),
                Open("file:///test.shader", "Shader \"T\" {}", 1),
                Request(2, "textDocument/hover", At(-1, 0)), Request(3, "textDocument/completion", At(8, 0)),
                Request(4, "textDocument/hover", At(0, 999)));
            JsonElement[] responses = session.Messages.Where(m => m.TryGetProperty("id", out _)).ToArray();
            Assert.Equal(-32602, Error(responses[1]));
            Assert.Equal(-32602, Error(responses[2]));
            Assert.Equal(JsonValueKind.Null, responses[3].GetProperty("result").ValueKind);
            Assert.Contains("Invalid ShaderLab settings", session.Log);
        }

        [Fact]
        public async Task DenseDiagnosticInputReplacesPreviousPublicationWithinTransportBudget()
        {
            Session session = await Run(Request(1, "initialize", "{}"), Notify("initialized", "{}"),
                Open("file:///test.shader", "Shader", 1), ChangeText(new string('@', 100000), 2));
            JsonElement latest = session.Messages.Last().GetProperty("params");
            Assert.Equal(2, latest.GetProperty("version").GetInt32());
            JsonElement diagnostics = latest.GetProperty("diagnostics");
            Assert.Equal(201, diagnostics.GetArrayLength());
            Assert.Equal("DiagnosticLimit", diagnostics[200].GetProperty("code").GetString());
            Assert.DoesNotContain("handler failed", session.Log);
        }

        [Fact]
        public async Task HlslLanguageMethodsUseSourceGeneratedProtocolResults()
        {
            string source = "float value; float f() { return value; }";
            string at = At(0, source.LastIndexOf("value", StringComparison.Ordinal));
            Session session = await Run(Request(1, "initialize", "{}"), Notify("initialized", "{}"),
                Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"file:///test.shader\",\"languageId\":\"hlsl\",\"version\":1,\"text\":\"" + JsonEncodedText.Encode(source) + "\"}}"),
                Request(2, "textDocument/definition", at), Request(3, "textDocument/hover", at), Request(4, "textDocument/completion", At(0, 31)));
            JsonElement[] responses = session.Messages.Where(m => m.TryGetProperty("id", out _)).ToArray();
            Assert.True(responses[0].GetProperty("result").GetProperty("capabilities").GetProperty("definitionProvider").GetBoolean());
            Assert.Equal(6, responses[1].GetProperty("result")[0].GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
            Assert.Contains("float value", responses[2].GetProperty("result").GetProperty("contents").GetProperty("value").GetString());
            Assert.True(responses[3].GetProperty("result").GetArrayLength() > 0);
        }

        [Fact]
        public async Task DotTriggerRequestReturnsMembersWithoutIdentifierPrefix()
        {
            string source = "struct S { float field; }; float f(S input) { input. }";
            string parameters = At(0, source.IndexOf("input. }", StringComparison.Ordinal) + 6);
            parameters = parameters.Substring(0, parameters.Length - 1) + ",\"context\":{\"triggerKind\":2,\"triggerCharacter\":\".\"}}";
            Session session = await Run(Request(1, "initialize", "{}"), Notify("initialized", "{}"),
                Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"file:///test.shader\",\"languageId\":\"hlsl\",\"version\":1,\"text\":\"" + JsonEncodedText.Encode(source) + "\"}}"),
                Request(2, "textDocument/completion", parameters));
            JsonElement result = session.Messages.Last().GetProperty("result");
            Assert.Contains(result.EnumerateArray(), item => item.GetProperty("label").GetString() == "field");
        }

        [Fact]
        public void AnalysisCacheTracksSnapshotIdentityAcrossReopen()
        {
            DocumentStore store = new DocumentStore();
            DocumentAnalysisStore analyses = new DocumentAnalysisStore();
            store.Open("file:///test.shader", "shaderlab", "Shader", 1);
            DocumentAnalysis original = analyses.GetOrAnalyze(store.Get("file:///test.shader")!);
            Assert.Same(original, analyses.GetOrAnalyze(store.Get("file:///test.shader")!));
            store.Change("file:///test.shader", 2, new[] { new DocumentChange("Shader \"T\" {}") });
            Assert.NotSame(original, analyses.GetOrAnalyze(store.Get("file:///test.shader")!));
            store.Close("file:///test.shader");
            store.Open("file:///test.shader", "shaderlab", "Shader", 1);
            Assert.False(store.IsCurrent("file:///test.shader", original.Source));
            Assert.NotSame(original, analyses.GetOrAnalyze(store.Get("file:///test.shader")!));
        }

        private static string At(int line, int character)
        {
            return "{\"textDocument\":{\"uri\":\"file:///test.shader\"},\"position\":{\"line\":" + line + ",\"character\":" + character + "}}";
        }
        private static string ChangeText(string text, int version)
        {
            return Notify("textDocument/didChange", "{\"textDocument\":{\"uri\":\"file:///test.shader\",\"version\":" + version + "},\"contentChanges\":[{\"text\":\"" + JsonEncodedText.Encode(text) + "\"}]}");
        }
    }
}
