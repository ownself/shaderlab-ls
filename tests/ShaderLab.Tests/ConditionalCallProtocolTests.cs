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
        private const string ConditionalCallDeclarations = "struct Left { float field; };\nstruct Right { int field; };\n#if defined(FEATURE)\nLeft make();\n#else\nRight make();\n#endif\n";
        private const string ConditionalCallUse = "float use() { return make().field; }";

        [Fact]
        public async Task ConditionalCallProtocolVersionsDiscardUnknownAndRestoreExactDefinitionsAndHover()
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "conditional-call-protocol.shader")).AbsoluteUri;
            string accepted = "Shader \"T\" {\nSubShader { Pass {\nHLSLPROGRAM\n" + ConditionalCallDeclarations + ConditionalCallUse + "\nENDHLSL\n} }\n}";
            string unknown = accepted.Replace("Right make();", "Missing make();", StringComparison.Ordinal);
            string position = ConditionalCallPosition(uri, 10);
            var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"unity\":{\"analysisVariant\":{\"mode\":\"symbolic\"}},\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(Path.GetTempPath()) + "\"}}}"), Notify("initialized", "{}"),
                Open(uri, accepted, 1), Request(2, "textDocument/definition", position), Request(3, "textDocument/hover", position),
                ConditionalCallChange(uri, unknown, 2), Request(4, "textDocument/definition", position), Request(5, "textDocument/hover", position),
                ConditionalCallChange(uri, accepted, 3), Request(6, "textDocument/definition", position), Request(7, "textDocument/hover", position));

            foreach (int id in new[] { 2, 6 })
            {
                AssertConditionalCallDefinitions(session, id, uri, (3, 20, 25), (4, 19, 24));
            }
            foreach (int id in new[] { 3, 7 }) { AssertConditionalCallHover(session, id); }
            Assert.Empty(ConditionalCallResult(session, 4).EnumerateArray());
            Assert.Equal(JsonValueKind.Null, ConditionalCallResult(session, 5).ValueKind);
            Assert.Equal(3, session.Server.Documents.Get(uri)!.Snapshot.Version);
            Assert.Equal(accepted, session.Server.Documents.Get(uri)!.Snapshot.Text);
            var reports = ConditionalCallPublications(session, uri);
            Assert.Equal(new[] { 1, 2, 3 }, reports.Select(pair => pair.message.GetProperty("params").GetProperty("version").GetInt32()).ToArray());
            Assert.InRange(reports[0].index, ConditionalCallResponseIndex(session, 1) + 1, ConditionalCallResponseIndex(session, 2) - 1);
            Assert.InRange(reports[1].index, ConditionalCallResponseIndex(session, 3) + 1, ConditionalCallResponseIndex(session, 4) - 1);
            Assert.InRange(reports[2].index, ConditionalCallResponseIndex(session, 5) + 1, ConditionalCallResponseIndex(session, 6) - 1);
            AssertConditionalCallProtocolHealthy(session, 7);
        }

        [Fact]
        public async Task SharedConditionalCallProtocolRefreshesHeaderOverlayWithoutChangingMainVersion()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-call-protocol-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "calls.hlsl");
                File.WriteAllText(header, ConditionalCallDeclarations);
                string dependency = new Uri(header).AbsoluteUri;
                string uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
                string text = "Shader \"T\" {\nHLSLINCLUDE\n#include \"calls.hlsl\"\n" + ConditionalCallUse + "\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
                string position = ConditionalCallPosition(uri, 3);
                string unknown = ConditionalCallDeclarations.Replace("Right make();", "Missing make();", StringComparison.Ordinal);
                string overlay = "\n" + ConditionalCallDeclarations.Replace("struct Left { float field; };", "struct Left { int field; };", StringComparison.Ordinal).Replace("struct Right { int field; };", "struct Right { float field; };", StringComparison.Ordinal);
                var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"unity\":{\"analysisVariant\":{\"mode\":\"symbolic\"}},\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(root) + "\"}}}"), Notify("initialized", "{}"),
                    Open(uri, text, 1), Request(2, "textDocument/definition", position), Request(3, "textDocument/hover", position),
                    Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"" + dependency + "\",\"languageId\":\"hlsl\",\"version\":1,\"text\":\"" + JsonEncodedText.Encode(unknown) + "\"}}"),
                    Request(4, "textDocument/definition", position), Request(5, "textDocument/hover", position),
                    ConditionalCallChange(dependency, overlay, 2), Request(6, "textDocument/definition", position), Request(7, "textDocument/hover", position),
                    Notify("textDocument/didClose", "{\"textDocument\":{\"uri\":\"" + dependency + "\"}}"),
                    Request(8, "textDocument/definition", position), Request(9, "textDocument/hover", position));

                foreach (int id in new[] { 2, 8 }) { AssertConditionalCallDefinitions(session, id, dependency, (0, 20, 25), (1, 19, 24)); }
                AssertConditionalCallDefinitions(session, 6, dependency, (1, 18, 23), (2, 21, 26));
                foreach (int id in new[] { 3, 7, 9 }) { AssertConditionalCallHover(session, id, shared: true); }
                Assert.Empty(ConditionalCallResult(session, 4).EnumerateArray());
                Assert.Equal(JsonValueKind.Null, ConditionalCallResult(session, 5).ValueKind);
                Assert.Equal(1, session.Server.Documents.Get(uri)!.Snapshot.Version);
                Assert.Equal(text, session.Server.Documents.Get(uri)!.Snapshot.Text);
                Assert.Null(session.Server.Documents.Get(dependency));
                var reports = ConditionalCallPublications(session, uri);
                // Open(uri), Open(dep) and Close(dep) publish synchronously; Change(dep) defers
                // dependent diagnostics behind queued requests and is coalesced by immediate Close(dep).
                Assert.Equal(3, reports.Length);
                Assert.All(reports, pair => Assert.Equal(1, pair.message.GetProperty("params").GetProperty("version").GetInt32()));
                foreach (var stage in new[] { (report: 1, before: 3, after: 4), (report: 2, before: 7, after: 8) })
                {
                    Assert.InRange(reports[stage.report].index, ConditionalCallResponseIndex(session, stage.before) + 1, ConditionalCallResponseIndex(session, stage.after) - 1);
                }
                AssertConditionalCallProtocolHealthy(session, 9);
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public async Task StructureCallProtocolUnknownEditAndRestorationKeepExactFieldProvenance()
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "structure-call-protocol.shader")).AbsoluteUri;
            string declarations = "struct Left { float field; };\nstruct Right { int field; };\nstruct S {float x;};\n#if defined(FEATURE)\nLeft make(S v);\n#else\nRight make(S v);\n#endif\n";
            string use = "S v; float use() { return make(v).field; }";
            string accepted = "Shader \"T\" {\nSubShader { Pass {\nHLSLPROGRAM\n" + declarations + use + "\nENDHLSL\n} }\n}";
            string unknown = accepted.Replace("Right make(S v);", "Right make(Missing v);", StringComparison.Ordinal);
            string position = "{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":11,\"character\":" + use.IndexOf("field", StringComparison.Ordinal) + "}}";
            var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"unity\":{\"analysisVariant\":{\"mode\":\"symbolic\"}},\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(Path.GetTempPath()) + "\"}}}"), Notify("initialized", "{}"),
                Open(uri, accepted, 1), Request(2, "textDocument/definition", position), Request(3, "textDocument/hover", position),
                ConditionalCallChange(uri, unknown, 2), Request(4, "textDocument/definition", position), Request(5, "textDocument/hover", position),
                ConditionalCallChange(uri, accepted, 3), Request(6, "textDocument/definition", position), Request(7, "textDocument/hover", position));
            foreach (int id in new[] { 2, 6 }) { AssertConditionalCallDefinitions(session, id, uri, (3, 20, 25), (4, 19, 24)); }
            foreach (int id in new[] { 3, 7 }) { AssertConditionalCallHover(session, id); }
            Assert.Empty(ConditionalCallResult(session, 4).EnumerateArray());
            Assert.Equal(JsonValueKind.Null, ConditionalCallResult(session, 5).ValueKind);
            Assert.Equal(3, session.Server.Documents.Get(uri)!.Snapshot.Version);
            Assert.Equal(accepted, session.Server.Documents.Get(uri)!.Snapshot.Text);
            AssertConditionalCallProtocolHealthy(session, 7);
        }
        private const string MatrixCallDeclarations = "struct Left { float field; };\nstruct Right { int field; };\n#if defined(FEATURE)\nLeft make(float2x3 v);\n#else\nRight make(float2x3 v);\n#endif\n";
        private const string MatrixCallUse = "float2x3 v; float use() { return make(v).field; }";

        [Fact]
        public async Task MatrixCallProtocolVersionsDiscardUnknownAndRestoreExactDefinitionsAndHover()
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "matrix-call-protocol.shader")).AbsoluteUri;
            string accepted = "Shader \"T\" {\nSubShader { Pass {\nHLSLPROGRAM\n" + MatrixCallDeclarations + MatrixCallUse + "\nENDHLSL\n} }\n}";
            string unknown = accepted.Replace("Right make(float2x3 v);", "Missing make(float2x3 v);", StringComparison.Ordinal);
            string position = MatrixCallPosition(uri, 10);
            var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"unity\":{\"analysisVariant\":{\"mode\":\"symbolic\"}},\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(Path.GetTempPath()) + "\"}}}"), Notify("initialized", "{}"),
                Open(uri, accepted, 1), Request(2, "textDocument/definition", position), Request(3, "textDocument/hover", position),
                ConditionalCallChange(uri, unknown, 2), Request(4, "textDocument/definition", position), Request(5, "textDocument/hover", position),
                ConditionalCallChange(uri, accepted, 3), Request(6, "textDocument/definition", position), Request(7, "textDocument/hover", position));

            foreach (int id in new[] { 2, 6 })
            {
                AssertConditionalCallDefinitions(session, id, uri, (3, 20, 25), (4, 19, 24));
            }
            foreach (int id in new[] { 3, 7 }) { AssertConditionalCallHover(session, id); }
            Assert.Empty(ConditionalCallResult(session, 4).EnumerateArray());
            Assert.Equal(JsonValueKind.Null, ConditionalCallResult(session, 5).ValueKind);
            Assert.Equal(3, session.Server.Documents.Get(uri)!.Snapshot.Version);
            Assert.Equal(accepted, session.Server.Documents.Get(uri)!.Snapshot.Text);
            var reports = ConditionalCallPublications(session, uri);
            Assert.Equal(new[] { 1, 2, 3 }, reports.Select(pair => pair.message.GetProperty("params").GetProperty("version").GetInt32()).ToArray());
            Assert.InRange(reports[0].index, ConditionalCallResponseIndex(session, 1) + 1, ConditionalCallResponseIndex(session, 2) - 1);
            Assert.InRange(reports[1].index, ConditionalCallResponseIndex(session, 3) + 1, ConditionalCallResponseIndex(session, 4) - 1);
            Assert.InRange(reports[2].index, ConditionalCallResponseIndex(session, 5) + 1, ConditionalCallResponseIndex(session, 6) - 1);
            AssertConditionalCallProtocolHealthy(session, 7);
        }

        [Fact]
        public async Task SharedMatrixCallProtocolRefreshesHeaderOverlayWithoutChangingMainVersion()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-matrix-protocol-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "calls.hlsl");
                File.WriteAllText(header, MatrixCallDeclarations);
                string dependency = new Uri(header).AbsoluteUri;
                string uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
                string text = "Shader \"T\" {\nHLSLINCLUDE\n#include \"calls.hlsl\"\n" + MatrixCallUse + "\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
                string position = MatrixCallPosition(uri, 3);
                string unknown = MatrixCallDeclarations.Replace("Right make(float2x3 v);", "Missing make(float2x3 v);", StringComparison.Ordinal);
                string overlay = "\n" + MatrixCallDeclarations.Replace("struct Left { float field; };", "struct Left { int field; };", StringComparison.Ordinal).Replace("struct Right { int field; };", "struct Right { float field; };", StringComparison.Ordinal);
                var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"unity\":{\"analysisVariant\":{\"mode\":\"symbolic\"}},\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(root) + "\"}}}"), Notify("initialized", "{}"),
                    Open(uri, text, 1), Request(2, "textDocument/definition", position), Request(3, "textDocument/hover", position),
                    Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"" + dependency + "\",\"languageId\":\"hlsl\",\"version\":1,\"text\":\"" + JsonEncodedText.Encode(unknown) + "\"}}"),
                    Request(4, "textDocument/definition", position), Request(5, "textDocument/hover", position),
                    ConditionalCallChange(dependency, overlay, 2), Request(6, "textDocument/definition", position), Request(7, "textDocument/hover", position),
                    Notify("textDocument/didClose", "{\"textDocument\":{\"uri\":\"" + dependency + "\"}}"),
                    Request(8, "textDocument/definition", position), Request(9, "textDocument/hover", position));

                foreach (int id in new[] { 2, 8 }) { AssertConditionalCallDefinitions(session, id, dependency, (0, 20, 25), (1, 19, 24)); }
                AssertConditionalCallDefinitions(session, 6, dependency, (1, 18, 23), (2, 21, 26));
                foreach (int id in new[] { 3, 7, 9 }) { AssertConditionalCallHover(session, id, shared: true); }
                Assert.Empty(ConditionalCallResult(session, 4).EnumerateArray());
                Assert.Equal(JsonValueKind.Null, ConditionalCallResult(session, 5).ValueKind);
                Assert.Equal(1, session.Server.Documents.Get(uri)!.Snapshot.Version);
                Assert.Equal(text, session.Server.Documents.Get(uri)!.Snapshot.Text);
                Assert.Null(session.Server.Documents.Get(dependency));
                var reports = ConditionalCallPublications(session, uri);
                // Open(uri), Open(dep) and Close(dep) publish synchronously; Change(dep) defers
                // dependent diagnostics behind queued requests and is coalesced by immediate Close(dep).
                Assert.Equal(3, reports.Length);
                Assert.All(reports, pair => Assert.Equal(1, pair.message.GetProperty("params").GetProperty("version").GetInt32()));
                foreach (var stage in new[] { (report: 1, before: 3, after: 4), (report: 2, before: 7, after: 8) })
                {
                    Assert.InRange(reports[stage.report].index, ConditionalCallResponseIndex(session, stage.before) + 1, ConditionalCallResponseIndex(session, stage.after) - 1);
                }
                AssertConditionalCallProtocolHealthy(session, 9);
            }
            finally { Directory.Delete(root, true); }
        }

        private static string MatrixCallPosition(string uri, int line)
        {
            return "{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":" + line + ",\"character\":42}}";
        }
        private const string ResourceCallDeclarations = "struct Left { float field; };\nstruct Right { int field; };\n#if defined(FEATURE)\nLeft make(Texture2D<float4> v, SamplerState s);\n#else\nRight make(Texture2D<float4> v, SamplerState s);\n#endif\n";
        private const string ResourceCallUse = "Texture2D<float4> v; SamplerState s; float use() { return make(v,s).field; }";

        [Fact]
        public async Task ResourceCallProtocolVersionsDiscardUnknownAndRestoreExactDefinitionsAndHover()
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "resource-call-protocol.shader")).AbsoluteUri;
            string accepted = "Shader \"T\" {\nSubShader { Pass {\nHLSLPROGRAM\n" + ResourceCallDeclarations + ResourceCallUse + "\nENDHLSL\n} }\n}";
            string unknown = accepted.Replace("Right make(Texture2D<float4> v, SamplerState s);", "Right make(Texture2D v, SamplerState s);", StringComparison.Ordinal);
            string position = ResourceCallPosition(uri, 10);
            var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"unity\":{\"analysisVariant\":{\"mode\":\"symbolic\"}},\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(Path.GetTempPath()) + "\"}}}"), Notify("initialized", "{}"),
                Open(uri, accepted, 1), Request(2, "textDocument/definition", position), Request(3, "textDocument/hover", position),
                ConditionalCallChange(uri, unknown, 2), Request(4, "textDocument/definition", position), Request(5, "textDocument/hover", position),
                ConditionalCallChange(uri, accepted, 3), Request(6, "textDocument/definition", position), Request(7, "textDocument/hover", position));

            foreach (int id in new[] { 2, 6 })
            {
                AssertConditionalCallDefinitions(session, id, uri, (3, 20, 25), (4, 19, 24));
            }
            foreach (int id in new[] { 3, 7 }) { AssertConditionalCallHover(session, id); }
            Assert.Empty(ConditionalCallResult(session, 4).EnumerateArray());
            Assert.Equal(JsonValueKind.Null, ConditionalCallResult(session, 5).ValueKind);
            Assert.Equal(3, session.Server.Documents.Get(uri)!.Snapshot.Version);
            Assert.Equal(accepted, session.Server.Documents.Get(uri)!.Snapshot.Text);
            var reports = ConditionalCallPublications(session, uri);
            Assert.Equal(new[] { 1, 2, 3 }, reports.Select(pair => pair.message.GetProperty("params").GetProperty("version").GetInt32()).ToArray());
            Assert.InRange(reports[0].index, ConditionalCallResponseIndex(session, 1) + 1, ConditionalCallResponseIndex(session, 2) - 1);
            Assert.InRange(reports[1].index, ConditionalCallResponseIndex(session, 3) + 1, ConditionalCallResponseIndex(session, 4) - 1);
            Assert.InRange(reports[2].index, ConditionalCallResponseIndex(session, 5) + 1, ConditionalCallResponseIndex(session, 6) - 1);
            AssertConditionalCallProtocolHealthy(session, 7);
        }

        [Fact]
        public async Task SharedResourceCallProtocolRefreshesHeaderOverlayWithoutChangingMainVersion()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-resource-protocol-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "calls.hlsl");
                File.WriteAllText(header, ResourceCallDeclarations);
                string dependency = new Uri(header).AbsoluteUri;
                string uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
                string text = "Shader \"T\" {\nHLSLINCLUDE\n#include \"calls.hlsl\"\n" + ResourceCallUse + "\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
                string position = ResourceCallPosition(uri, 3);
                string unknown = ResourceCallDeclarations.Replace("Right make(Texture2D<float4> v, SamplerState s);", "Right make(Texture2D v, SamplerState s);", StringComparison.Ordinal);
                string overlay = "\n" + ResourceCallDeclarations.Replace("struct Left { float field; };", "struct Left { int field; };", StringComparison.Ordinal).Replace("struct Right { int field; };", "struct Right { float field; };", StringComparison.Ordinal);
                var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"unity\":{\"analysisVariant\":{\"mode\":\"symbolic\"}},\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(root) + "\"}}}"), Notify("initialized", "{}"),
                    Open(uri, text, 1), Request(2, "textDocument/definition", position), Request(3, "textDocument/hover", position),
                    Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"" + dependency + "\",\"languageId\":\"hlsl\",\"version\":1,\"text\":\"" + JsonEncodedText.Encode(unknown) + "\"}}"),
                    Request(4, "textDocument/definition", position), Request(5, "textDocument/hover", position),
                    ConditionalCallChange(dependency, overlay, 2), Request(6, "textDocument/definition", position), Request(7, "textDocument/hover", position),
                    Notify("textDocument/didClose", "{\"textDocument\":{\"uri\":\"" + dependency + "\"}}"),
                    Request(8, "textDocument/definition", position), Request(9, "textDocument/hover", position));

                foreach (int id in new[] { 2, 8 }) { AssertConditionalCallDefinitions(session, id, dependency, (0, 20, 25), (1, 19, 24)); }
                AssertConditionalCallDefinitions(session, 6, dependency, (1, 18, 23), (2, 21, 26));
                foreach (int id in new[] { 3, 7, 9 }) { AssertConditionalCallHover(session, id, shared: true); }
                Assert.Empty(ConditionalCallResult(session, 4).EnumerateArray());
                Assert.Equal(JsonValueKind.Null, ConditionalCallResult(session, 5).ValueKind);
                Assert.Equal(1, session.Server.Documents.Get(uri)!.Snapshot.Version);
                Assert.Equal(text, session.Server.Documents.Get(uri)!.Snapshot.Text);
                Assert.Null(session.Server.Documents.Get(dependency));
                var reports = ConditionalCallPublications(session, uri);
                // Open(uri), Open(dep) and Close(dep) publish synchronously; Change(dep) defers
                // dependent diagnostics behind queued requests and is coalesced by immediate Close(dep).
                Assert.Equal(3, reports.Length);
                Assert.All(reports, pair => Assert.Equal(1, pair.message.GetProperty("params").GetProperty("version").GetInt32()));
                foreach (var stage in new[] { (report: 1, before: 3, after: 4), (report: 2, before: 7, after: 8) })
                {
                    Assert.InRange(reports[stage.report].index, ConditionalCallResponseIndex(session, stage.before) + 1, ConditionalCallResponseIndex(session, stage.after) - 1);
                }
                AssertConditionalCallProtocolHealthy(session, 9);
            }
            finally { Directory.Delete(root, true); }
        }

        private static string ResourceCallPosition(string uri, int line)
        {
            return "{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":" + line + ",\"character\":68}}";
        }
        private static string ConditionalCallPosition(string uri, int line)
        {
            return "{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":" + line + ",\"character\":28}}";
        }
        private static string ConditionalCallChange(string uri, string text, int version)
        {
            return Notify("textDocument/didChange", "{\"textDocument\":{\"uri\":\"" + uri + "\",\"version\":" + version + "},\"contentChanges\":[{\"text\":\"" + JsonEncodedText.Encode(text) + "\"}]}");
        }
        private static int ConditionalCallResponseIndex(Session session, int id)
        {
            return session.Messages.FindIndex(message => message.TryGetProperty("id", out var value) && value.ValueKind == JsonValueKind.Number && value.GetInt32() == id);
        }
        private static JsonElement ConditionalCallResult(Session session, int id)
        {
            return Assert.Single(session.Messages, message => message.TryGetProperty("id", out var value) && value.ValueKind == JsonValueKind.Number && value.GetInt32() == id).GetProperty("result");
        }
        private static (JsonElement message, int index)[] ConditionalCallPublications(Session session, string uri)
        {
            return session.Messages.Select((message, index) => (message, index)).Where(pair => pair.message.TryGetProperty("method", out var method) && method.GetString() == "textDocument/publishDiagnostics" && pair.message.GetProperty("params").GetProperty("uri").GetString() == uri).ToArray();
        }
        private static void AssertConditionalCallDefinitions(Session session, int id, string uri, params (int line, int start, int end)[] expected)
        {
            var locations = ConditionalCallResult(session, id).EnumerateArray().ToArray();
            Assert.All(locations, location => Assert.Equal(uri, location.GetProperty("uri").GetString()));
            var ranges = locations.Select(location => location.GetProperty("range")).Select(range => (
                range.GetProperty("start").GetProperty("line").GetInt32(), range.GetProperty("start").GetProperty("character").GetInt32(),
                range.GetProperty("end").GetProperty("line").GetInt32(), range.GetProperty("end").GetProperty("character").GetInt32())).OrderBy(range => range).ToArray();
            Assert.Equal(expected.Select(range => (range.line, range.start, range.line, range.end)).OrderBy(range => range).ToArray(), ranges);
        }
        private static void AssertConditionalCallHover(Session session, int id, bool shared = false)
        {
            var hover = ConditionalCallResult(session, id);
            var expected = new[] { "Conditional declaration analysis; variant not selected.", "Field float field", "Field int field" }.AsEnumerable();
            if (shared) { expected = expected.Append("Shared source: candidates from consuming Program entries; entry not selected."); }
            Assert.Equal("markdown", hover.GetProperty("contents").GetProperty("kind").GetString());
            var actualLines = hover.GetProperty("contents").GetProperty("value").GetString()!
                .Split('\n')
                .Where(line => !string.IsNullOrEmpty(line) && !line.StartsWith("```", StringComparison.Ordinal))
                .OrderBy(value => value, StringComparer.Ordinal).ToArray();
            Assert.Equal(expected.OrderBy(value => value, StringComparer.Ordinal).ToArray(), actualLines);
            var range = hover.GetProperty("range");
            Assert.True(range.GetProperty("start").GetProperty("line").GetInt32() > 0);
            Assert.Equal(range.GetProperty("start").GetProperty("line").GetInt32(), range.GetProperty("end").GetProperty("line").GetInt32());
            Assert.Equal(5, range.GetProperty("end").GetProperty("character").GetInt32() - range.GetProperty("start").GetProperty("character").GetInt32());
        }
        private static void AssertConditionalCallProtocolHealthy(Session session, int lastId)
        {
            Assert.Equal(Enumerable.Range(1, lastId).ToArray(), session.Messages.Where(message => message.TryGetProperty("id", out _)).Select(message => message.GetProperty("id").GetInt32()).ToArray());
            Assert.DoesNotContain(session.Messages, message => message.TryGetProperty("error", out _));
            Assert.DoesNotContain("handler failed", session.Log);
        }
    }
}
