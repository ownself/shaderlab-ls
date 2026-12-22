using System;
using System.IO;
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
        public async Task SharedSourceQueriesRefreshAcrossWatchedDependencyDeleteRecreate()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-watched-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "shared.hlsl"); File.WriteAllText(header, "float target;");
                string main = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri; string dependency = new Uri(header).AbsoluteUri;
                string text = "Shader \"T\" {\nHLSLINCLUDE\n#include \"shared.hlsl\"\nfloat helper(){return target;}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
                string position = "{\"textDocument\":{\"uri\":\"" + main + "\"},\"position\":{\"line\":3,\"character\":23}}";
                var session = await Run(connection =>
                {
                    connection.Register("test/deleteDependency", (parameters, cancellation) => { File.Delete(header); return Task.FromResult(default(JsonElement)); });
                    connection.Register("test/recreateDependency", (parameters, cancellation) => { File.WriteAllText(header, "\nint target;"); return Task.FromResult(default(JsonElement)); });
                }, Request(1, "initialize", "{\"initializationOptions\":{\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(root) + "\"}}}"), Notify("initialized", "{}"),
                    Open(main, text, 1), Request(2, "textDocument/definition", position), Request(3, "test/deleteDependency", "{}"),
                    Notify("workspace/didChangeWatchedFiles", "{\"changes\":[{\"uri\":\"" + dependency + "\",\"type\":3}]}"), Request(4, "textDocument/definition", position),
                    Request(5, "test/recreateDependency", "{}"), Notify("workspace/didChangeWatchedFiles", "{\"changes\":[{\"uri\":\"" + dependency + "\",\"type\":1}]}"),
                    Request(6, "textDocument/definition", position), Request(7, "textDocument/hover", position));
                int Index(int number) { return session.Messages.FindIndex(m => m.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.GetInt32() == number); }
                JsonElement Result(int number) { return session.Messages[Index(number)].GetProperty("result"); }
                foreach (int number in new[] { 2, 6 })
                {
                    var location = Assert.Single(Result(number).EnumerateArray()); Assert.Equal(dependency, location.GetProperty("uri").GetString());
                    Assert.Equal(number == 2 ? 0 : 1, location.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
                }
                Assert.Empty(Result(4).EnumerateArray()); Assert.Contains("int target", Result(7).GetRawText());
                var publications = session.Messages.Select((message, index) => (message, index)).Where(pair => pair.message.TryGetProperty("method", out var method) && method.GetString() == "textDocument/publishDiagnostics" && pair.message.GetProperty("params").GetProperty("uri").GetString() == main).ToArray();
                Assert.Equal(3, publications.Length); Assert.All(publications, pair => Assert.Equal(1, pair.message.GetProperty("params").GetProperty("version").GetInt32()));
                Assert.InRange(publications[1].index, Index(3) + 1, Index(4) - 1); Assert.InRange(publications[2].index, Index(5) + 1, Index(6) - 1);
                Assert.DoesNotContain(session.Messages, m => m.TryGetProperty("error", out _)); Assert.DoesNotContain("handler failed", session.Log);
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public async Task MissingMemberRecoveryCompletesOverProtocolBeyondLegacyVariantBudget()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-recovery-protocol-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                File.WriteAllText(Path.Combine(root, "many.hlsl"), string.Concat(Enumerable.Range(0, 8).Select(i => "#if F" + i + "\nfloat yes" + i + ";\n#else\nfloat no" + i + ";\n#endif\n")) + "struct S {float field;};");
                foreach (bool shader in new[] { false, true })
                {
                    string uri = new Uri(Path.Combine(root, shader ? "main.shader" : "main.hlsl")).AbsoluteUri;
                    string body = "#include \"many.hlsl\"\nfloat helper(S input){return input.;}";
                    string text = shader ? "Shader \"T\" {\nHLSLINCLUDE\n" + body + "\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }" : body;
                    string Position(int character = 35) { return "{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":" + (shader ? 3 : 1) + ",\"character\":" + character + "}}"; }
                    string Change(int version, string content) { return Notify("textDocument/didChange", "{\"textDocument\":{\"uri\":\"" + uri + "\",\"version\":" + version + "},\"contentChanges\":[{\"text\":\"" + JsonEncodedText.Encode(content) + "\"}]}"); }
                    var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(root) + "\"}}}"), Notify("initialized", "{}"),
                        Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"" + uri + "\",\"languageId\":\"" + (shader ? "shaderlab" : "hlsl") + "\",\"version\":1,\"text\":\"" + JsonEncodedText.Encode(text) + "\"}}"),
                        Request(2, "textDocument/completion", Position()), Request(6, "textDocument/definition", Position(30)), Change(2, text.Replace("input.;", "input.field;", StringComparison.Ordinal)),
                        Request(3, "textDocument/definition", Position()), Request(4, "textDocument/completion", Position()),
                        Change(3, text), Request(5, "textDocument/completion", Position()), Request(7, "textDocument/definition", Position(30)),
                        Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"" + new Uri(Path.Combine(root, "many.hlsl")).AbsoluteUri + "\",\"languageId\":\"hlsl\",\"version\":1,\"text\":\"" + JsonEncodedText.Encode(File.ReadAllText(Path.Combine(root, "many.hlsl")).Replace("float field", "int field", StringComparison.Ordinal)) + "\"}}"),
                        Request(8, "textDocument/completion", Position()),
                        Notify("textDocument/didClose", "{\"textDocument\":{\"uri\":\"" + new Uri(Path.Combine(root, "many.hlsl")).AbsoluteUri + "\"}}"), Request(9, "textDocument/completion", Position()));
                    JsonElement Result(int number) { return session.Messages.Single(m => m.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.GetInt32() == number).GetProperty("result"); }
                    foreach (int number in new[] { 2, 4, 5 })
                    {
                        var item = Assert.Single(Result(number).EnumerateArray()); Assert.Equal("field", item.GetProperty("label").GetString()); Assert.Equal(5, item.GetProperty("kind").GetInt32());
                    }
                    if (shader) { Assert.Empty(Result(6).EnumerateArray()); Assert.Empty(Result(7).EnumerateArray()); }
                    else
                    {
                        // Standalone source-only recovery can still bind the parameter.
                        Assert.Equal(Result(6).GetRawText(), Result(7).GetRawText());
                    }
                    foreach (int number in new[] { 8, 9 })
                    {
                        var field = Assert.Single(Result(number).EnumerateArray()); Assert.Equal("field", field.GetProperty("label").GetString());
                        Assert.Equal(number == 8 ? "int" : "float", field.GetProperty("detail").GetString());
                    }
                    var definition = Assert.Single(Result(3).EnumerateArray()); Assert.Equal(new Uri(Path.Combine(root, "many.hlsl")).AbsoluteUri, definition.GetProperty("uri").GetString());
                    Assert.Equal(40, definition.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
                    Assert.DoesNotContain("Conditional candidate budget exceeded", session.Log); Assert.DoesNotContain("handler failed", session.Log);
                }
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public async Task SharedConditionalMembersCompleteAtIdentifierStartAndPrefixOverProtocol()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-shared-member-protocol-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
                string text = "Shader \"T\" {\nHLSLINCLUDE\nstruct S {\n#if FEATURE\nfloat field;\n#else\nint field;\n#endif\n};\nfloat helper(S input){return input.field;}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
                string Position(int character) { return "{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":9,\"character\":" + character + "}}"; }
                var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"unity\":{\"analysisVariant\":{\"mode\":\"symbolic\"}},\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(root) + "\"}}}"), Notify("initialized", "{}"),
                    Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"" + uri + "\",\"languageId\":\"shaderlab\",\"version\":1,\"text\":\"" + JsonEncodedText.Encode(text) + "\"}}"),
                    Request(2, "textDocument/completion", Position(35)), Request(3, "textDocument/completion", Position(37)), Request(4, "textDocument/definition", Position(37)));
                JsonElement Result(int id) { return session.Messages.Single(m => m.TryGetProperty("id", out var value) && value.ValueKind == JsonValueKind.Number && value.GetInt32() == id).GetProperty("result"); }
                foreach (int id in new[] { 2, 3 })
                {
                    var field = Assert.Single(Result(id).EnumerateArray()); Assert.Equal("field", field.GetProperty("label").GetString());
                    Assert.Equal(5, field.GetProperty("kind").GetInt32()); Assert.Contains("float", field.GetProperty("detail").GetString()); Assert.Contains("int", field.GetProperty("detail").GetString());
                }
                var definitions = Result(4).EnumerateArray().ToArray(); Assert.Equal(2, definitions.Length);
                Assert.All(definitions, location => Assert.Equal(uri, location.GetProperty("uri").GetString()));
                Assert.Equal(new[] { 4, 6 }, definitions.Select(location => location.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32()).OrderBy(line => line));
                Assert.DoesNotContain("handler failed", session.Log);
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public async Task SharedSourceQueriesSwitchSearchRootsOverConfigurationProtocol()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-shared-settings-" + Guid.NewGuid().ToString("N"));
            string first = Path.Combine(root, "first"), second = Path.Combine(root, "second"); Directory.CreateDirectory(first); Directory.CreateDirectory(second);
            try
            {
                File.WriteAllText(Path.Combine(first, "config.hlsl"), "float target;"); File.WriteAllText(Path.Combine(second, "config.hlsl"), "\nint target;");
                string uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
                string text = "Shader \"T\" {\nHLSLINCLUDE\n#include \"config.hlsl\"\nfloat helper(){return target;}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
                string Includes(string directory) { return "{\"projectRoot\":\"" + JsonEncodedText.Encode(root) + "\",\"includeDirectories\":[\"" + JsonEncodedText.Encode(directory) + "\"]}"; }
                string Position() { return "{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":3,\"character\":23}}"; }
                var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"includes\":" + Includes(first) + "}}"), Notify("initialized", "{}"),
                    Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"" + uri + "\",\"languageId\":\"shaderlab\",\"version\":1,\"text\":\"" + JsonEncodedText.Encode(text) + "\"}}"),
                    Request(2, "textDocument/definition", Position()),
                    Notify("workspace/didChangeConfiguration", "{\"settings\":{\"shaderlab\":{\"includes\":" + Includes(second) + "}}}"), Request(3, "textDocument/definition", Position()), Request(4, "textDocument/hover", Position()),
                    Notify("workspace/didChangeConfiguration", "{\"settings\":{\"shaderlab\":{\"includes\":" + Includes(first) + "}}}"), Request(5, "textDocument/definition", Position()));
                JsonElement Result(int id) { return session.Messages.Single(m => m.TryGetProperty("id", out var value) && value.ValueKind == JsonValueKind.Number && value.GetInt32() == id).GetProperty("result"); }
                foreach (int id in new[] { 2, 3, 5 })
                {
                    var location = Assert.Single(Result(id).EnumerateArray());
                    Assert.Equal(new Uri(Path.Combine(id == 3 ? second : first, "config.hlsl")).AbsoluteUri, location.GetProperty("uri").GetString());
                    Assert.Equal(id == 3 ? 1 : 0, location.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
                }
                Assert.Contains("int target", Result(4).GetProperty("contents").GetProperty("value").GetString()); Assert.DoesNotContain("handler failed", session.Log);
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public async Task SharedSourceQueriesRefreshAcrossDependencyOverlayLifecycle()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-shared-protocol-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "shared.hlsl"); File.WriteAllText(header, "float target;");
                string uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri; string dependency = new Uri(header).AbsoluteUri;
                string text = "Shader \"T\" {\nHLSLINCLUDE\n#include \"shared.hlsl\"\nfloat helper(){return target;}\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat b;\nENDHLSL\n} } }";
                string Position(int character) { return "{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":3,\"character\":" + character + "}}"; }
                string Open(string target, string language, string content) { return Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"" + target + "\",\"languageId\":\"" + language + "\",\"version\":1,\"text\":\"" + JsonEncodedText.Encode(content) + "\"}}"); }
                var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(root) + "\"}}}"), Notify("initialized", "{}"),
                    Open(uri, "shaderlab", text), Request(2, "textDocument/definition", Position(23)),
                    Open(dependency, "hlsl", "\nint target;"), Request(3, "textDocument/definition", Position(23)), Request(4, "textDocument/hover", Position(23)), Request(5, "textDocument/completion", Position(24)),
                    Notify("textDocument/didChange", "{\"textDocument\":{\"uri\":\"" + dependency + "\",\"version\":2},\"contentChanges\":[{\"text\":\"\\n\\nuint target;\"}]}"), Request(6, "textDocument/definition", Position(23)),
                    Notify("textDocument/didClose", "{\"textDocument\":{\"uri\":\"" + dependency + "\"}}"), Request(7, "textDocument/definition", Position(23)), Request(8, "textDocument/hover", Position(23)));
                JsonElement Result(int id) { return session.Messages.Single(m => m.TryGetProperty("id", out var value) && value.ValueKind == JsonValueKind.Number && value.GetInt32() == id).GetProperty("result"); }
                foreach (int id in new[] { 2, 3, 6, 7 })
                {
                    var location = Assert.Single(Result(id).EnumerateArray()); Assert.Equal(dependency, location.GetProperty("uri").GetString());
                    Assert.Equal(id == 3 ? 1 : id == 6 ? 2 : 0, location.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
                }
                Assert.Contains("int target", Result(4).GetProperty("contents").GetProperty("value").GetString());
                Assert.Contains("float target", Result(8).GetProperty("contents").GetProperty("value").GetString());
                var completion = Assert.Single(Result(5).EnumerateArray(), item => item.GetProperty("label").GetString() == "target");
                Assert.Contains("int", completion.GetProperty("detail").GetString()); Assert.DoesNotContain("handler failed", session.Log);
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public async Task ShaderProgramsUseGuardedFallbackIndependentlyOverProtocol()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-program-protocol-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "many.hlsl");
                File.WriteAllText(header, string.Concat(Enumerable.Range(0, 8).Select(i => "#if F" + i + "\nfloat yes" + i + ";\n#else\nfloat no" + i + ";\n#endif\n")) + "float target;");
                string uri = new Uri(Path.Combine(root, "main.shader")).AbsoluteUri;
                string text = "Shader \"T\" {\nHLSLINCLUDE\n#include \"many.hlsl\"\nENDHLSL\nSubShader { Pass { HLSLPROGRAM\nfloat privateA;\nfloat f(){return target;}\nENDHLSL\n} Pass { HLSLPROGRAM\nfloat g(){return target + privateA;}\nENDHLSL\n} } }";
                string Position(int line, int character) { return "{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":" + line + ",\"character\":" + character + "}}"; }
                var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(root) + "\"}}}"), Notify("initialized", "{}"),
                    Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"" + uri + "\",\"languageId\":\"shaderlab\",\"version\":1,\"text\":\"" + JsonEncodedText.Encode(text) + "\"}}"),
                    Request(2, "textDocument/definition", Position(6, 18)), Request(3, "textDocument/definition", Position(9, 18)),
                    Request(4, "textDocument/hover", Position(9, 18)), Request(5, "textDocument/completion", Position(9, 19)), Request(6, "textDocument/definition", Position(9, 27)),
                    Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"" + new Uri(header).AbsoluteUri + "\",\"languageId\":\"hlsl\",\"version\":1,\"text\":\"" + JsonEncodedText.Encode("\n" + File.ReadAllText(header)) + "\"}}"),
                    Request(7, "textDocument/definition", Position(6, 18)), Request(8, "textDocument/definition", Position(9, 18)),
                    Notify("textDocument/didChange", "{\"textDocument\":{\"uri\":\"" + new Uri(header).AbsoluteUri + "\",\"version\":2},\"contentChanges\":[{\"text\":\"" + JsonEncodedText.Encode("\n\n" + File.ReadAllText(header)) + "\"}]}"),
                    Request(9, "textDocument/definition", Position(6, 18)), Request(10, "textDocument/definition", Position(9, 18)),
                    Notify("textDocument/didClose", "{\"textDocument\":{\"uri\":\"" + new Uri(header).AbsoluteUri + "\"}}"),
                    Request(11, "textDocument/definition", Position(6, 18)), Request(12, "textDocument/definition", Position(9, 18)));
                JsonElement Result(int id) { return session.Messages.Single(m => m.TryGetProperty("id", out var value) && value.ValueKind == JsonValueKind.Number && value.GetInt32() == id).GetProperty("result"); }
                Assert.Equal(new Uri(header).AbsoluteUri, Assert.Single(Result(2).EnumerateArray()).GetProperty("uri").GetString());
                Assert.Equal(new Uri(header).AbsoluteUri, Assert.Single(Result(3).EnumerateArray()).GetProperty("uri").GetString());
                Assert.Contains("target", Result(4).GetProperty("contents").GetProperty("value").GetString());
                Assert.Contains(Result(5).EnumerateArray(), item => item.GetProperty("label").GetString() == "target");
                Assert.Empty(Result(6).EnumerateArray()); Assert.DoesNotContain("handler failed", session.Log);
                Assert.DoesNotContain("Conditional candidate budget exceeded", session.Log);
                foreach (int id in new[] { 2, 3, 7, 8, 9, 10, 11, 12 })
                {
                    int line = id == 7 || id == 8 ? 41 : id == 9 || id == 10 ? 42 : 40;
                    var location = Assert.Single(Result(id).EnumerateArray());
                    Assert.Equal(new Uri(header).AbsoluteUri, location.GetProperty("uri").GetString());
                    Assert.Equal(line, location.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
                    Assert.Equal(6, location.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
                }
                Assert.Equal(6, Assert.Single(Result(3).EnumerateArray()).GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public async Task GuardedOrdinaryGuardedTransitionsDoNotRetainStaleAttachments()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-guarded-transition-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string many = string.Concat(Enumerable.Range(0, 8).Select(i => "#if F" + i + "\nfloat yes" + i + ";\n#else\nfloat no" + i + ";\n#endif\n"));
                string header = Path.Combine(root, "many.hlsl"); File.WriteAllText(header, many + "float target;");
                string uri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri; string dependency = new Uri(header).AbsoluteUri;
                string text = "#include \"many.hlsl\"\nfloat f(){return target;}";
                string Open(string target, string content) { return Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"" + target + "\",\"languageId\":\"hlsl\",\"version\":1,\"text\":\"" + JsonEncodedText.Encode(content) + "\"}}"); }
                string Position() { return "{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":1,\"character\":18}}"; }
                var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(root) + "\"}}}"), Notify("initialized", "{}"),
                    Open(uri, text), Request(2, "textDocument/definition", Position()),
                    Open(dependency, "int target;"), Request(3, "textDocument/definition", Position()), Request(4, "textDocument/hover", Position()),
                    Notify("textDocument/didClose", "{\"textDocument\":{\"uri\":\"" + dependency + "\"}}"), Request(5, "textDocument/definition", Position()), Request(6, "textDocument/hover", Position()));
                JsonElement Result(int id) { return session.Messages.Single(m => m.TryGetProperty("id", out var value) && value.ValueKind == JsonValueKind.Number && value.GetInt32() == id).GetProperty("result"); }
                int Line(int id) { return Assert.Single(Result(id).EnumerateArray()).GetProperty("range").GetProperty("start").GetProperty("line").GetInt32(); }
                Assert.Equal(40, Line(2)); Assert.Equal(0, Line(3)); Assert.Equal(40, Line(5));
                Assert.Contains("int target", Result(4).GetProperty("contents").GetProperty("value").GetString());
                Assert.Contains("float target", Result(6).GetProperty("contents").GetProperty("value").GetString());
                Assert.DoesNotContain("handler failed", session.Log);
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public async Task GuardedFallbackRefreshesHeaderOverlayWithoutChangingMainVersion()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-guarded-overlay-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string prefix = string.Concat(Enumerable.Range(0, 8).Select(i => "#if F" + i + "\nfloat yes" + i + ";\n#else\nfloat no" + i + ";\n#endif\n"));
                string header = Path.Combine(root, "many.hlsl"); File.WriteAllText(header, prefix + "float target;");
                string uri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri; string headerUri = new Uri(header).AbsoluteUri;
                string text = "#include \"many.hlsl\"\nfloat f(){return target;}";
                string Open(string target, string content) { return Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"" + target + "\",\"languageId\":\"hlsl\",\"version\":1,\"text\":\"" + JsonEncodedText.Encode(content) + "\"}}"); }
                string Position() { return "{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":1,\"character\":18}}"; }
                var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(root) + "\"}}}"), Notify("initialized", "{}"),
                    Open(uri, text), Request(2, "textDocument/definition", Position()), Open(headerUri, "\n" + prefix + "float target;"), Request(3, "textDocument/definition", Position()),
                    Notify("textDocument/didClose", "{\"textDocument\":{\"uri\":\"" + headerUri + "\"}}"), Request(4, "textDocument/definition", Position()));
                int Line(int id) { return Assert.Single(session.Messages.Single(m => m.TryGetProperty("id", out var value) && value.ValueKind == JsonValueKind.Number && value.GetInt32() == id).GetProperty("result").EnumerateArray()).GetProperty("range").GetProperty("start").GetProperty("line").GetInt32(); }
                Assert.Equal(Line(2) + 1, Line(3)); Assert.Equal(Line(2), Line(4));
                Assert.DoesNotContain("handler failed", session.Log);
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public async Task GuardedQueryCandidateExhaustionIsLoggedNotInternalError()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-query-budget-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                File.WriteAllText(Path.Combine(root, "many.hlsl"), string.Concat(Enumerable.Range(0, 130).Select(i => "#if F" + i + "\nfloat target;\n#endif\n")));
                string uri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri; string text = "#include \"many.hlsl\"\nfloat f(){return target;}";
                var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"unity\":{\"analysisVariant\":{\"mode\":\"symbolic\"}},\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(root) + "\"}}}"), Notify("initialized", "{}"),
                    Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"" + uri + "\",\"languageId\":\"hlsl\",\"version\":1,\"text\":\"" + JsonEncodedText.Encode(text) + "\"}}"),
                    Request(2, "textDocument/definition", "{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":1,\"character\":18}}"));
                var response = Assert.Single(session.Messages, m => m.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.GetInt32() == 2);
                Assert.Empty(response.GetProperty("result").EnumerateArray());
                Assert.Contains("Guarded lookup candidate budget exceeded", session.Log); Assert.DoesNotContain("handler failed", session.Log);
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public async Task ConditionalBudgetFallbackReturnsCrossFileDefinitionOverProtocol()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-guarded-protocol-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "many.hlsl");
                File.WriteAllText(header, string.Concat(Enumerable.Range(0, 8).Select(i => "#if F" + i + "\nfloat yes" + i + ";\n#else\nfloat no" + i + ";\n#endif\n")) + "float target;");
                string uri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri;
                string text = "#include \"many.hlsl\"\nfloat f(){return target;}";
                var session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(root) + "\"}}}"), Notify("initialized", "{}"),
                    Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"" + uri + "\",\"languageId\":\"hlsl\",\"version\":1,\"text\":\"" + JsonEncodedText.Encode(text) + "\"}}"),
                    Request(2, "textDocument/definition", "{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":1,\"character\":18}}"),
                    Request(3, "textDocument/completion", "{\"textDocument\":{\"uri\":\"" + uri + "\"},\"position\":{\"line\":1,\"character\":19}}"));
                var completion = Assert.Single(session.Messages, m => m.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.GetInt32() == 3);
                Assert.Contains(completion.GetProperty("result").EnumerateArray(), item => item.GetProperty("label").GetString() == "target");
                var response = Assert.Single(session.Messages, m => m.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.GetInt32() == 2);
                Assert.Equal(new Uri(header).AbsoluteUri, Assert.Single(response.GetProperty("result").EnumerateArray()).GetProperty("uri").GetString());
                Assert.DoesNotContain("handler failed", session.Log);
            }
            finally { Directory.Delete(root, true); }
        }
        [Fact]
        public async Task NativeWatchersRegisterOnlyWhenClientSupportsThemAndConsumeResponse()
        {
            var session = await Run(Request(1, "initialize", "{\"rootUri\":\"file:///workspace\",\"capabilities\":{\"workspace\":{\"didChangeWatchedFiles\":{\"dynamicRegistration\":true}}}}"),
                Notify("initialized", "{}"), "{\"jsonrpc\":\"2.0\",\"id\":\"shaderlab-server-1\",\"result\":null}",
                Notify("workspace/didChangeWatchedFiles", "{\"changes\":[]}"));
            var registration = Assert.Single(session.Messages, m => m.TryGetProperty("method", out var method) && method.GetString() == "client/registerCapability");
            Assert.Equal(7, registration.GetProperty("params").GetProperty("registrations")[0].GetProperty("registerOptions").GetProperty("watchers")[0].GetProperty("kind").GetInt32());
            Assert.DoesNotContain("Ignoring untracked", session.Log);
        }
        [Fact]
        public async Task DependencyOverlayOpenEditCloseRepublishesUnchangedMain()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-protocol-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string dependency = Path.Combine(root, "shared.hlsl"); File.WriteAllText(dependency, "float disk;");
                string mainUri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri;
                string depUri = new Uri(dependency).AbsoluteUri;
                string OpenHlsl(string uri, string text) { return Notify("textDocument/didOpen", "{\"textDocument\":{\"uri\":\"" + uri + "\",\"languageId\":\"hlsl\",\"version\":1,\"text\":\"" + JsonEncodedText.Encode(text) + "\"}}"); }
                Session session = await Run(Request(1, "initialize", "{\"initializationOptions\":{\"includes\":{\"projectRoot\":\"" + JsonEncodedText.Encode(root) + "\"}}}"), Notify("initialized", "{}"),
                    OpenHlsl(mainUri, "#include \"shared.hlsl\"\nfloat main;"), OpenHlsl(depUri, "float overlay;"),
                    Notify("textDocument/didChange", "{\"textDocument\":{\"uri\":\"" + depUri + "\",\"version\":2},\"contentChanges\":[{\"text\":\"float edited;\"}]}"),
                    Notify("textDocument/didClose", "{\"textDocument\":{\"uri\":\"" + depUri + "\"}}"));
                var mainReports = session.Messages.Where(m => m.TryGetProperty("method", out _) && m.GetProperty("params").GetProperty("uri").GetString() == mainUri).ToArray();
                // didOpen(main), didOpen(dep), and didClose(dep) publish main synchronously;
                // didChange(dep) defers main and is coalesced when didClose(dep) immediately supersedes it.
                Assert.Equal(3, mainReports.Length);
                Assert.All(mainReports, m => Assert.Equal(1, m.GetProperty("params").GetProperty("version").GetInt32()));
                Assert.DoesNotContain("handler failed", session.Log);
            }
            finally { Directory.Delete(root, true); }
        }
    }
    public sealed class EntryTraversalTests
    {
        [Fact]
        public void CyclesMissingFilesAndChangedDependenciesAreCapturedWithoutBinding()
        {
            string root = Path.Combine(Path.GetTempPath(), "shaderlab-traversal-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            try
            {
                string a = Path.Combine(root, "a.hlsl"); string b = Path.Combine(root, "b.hlsl");
                File.WriteAllText(b, "#include \"a.hlsl\"\n#include \"missing.hlsl\"\nfloat external;");
                DocumentStore store = new DocumentStore(); string uri = new Uri(a).AbsoluteUri;
                store.Open(uri, "hlsl", "#include \"b.hlsl\"\nfloat own;", 1);
                var analysis = new DocumentAnalysis(store.Get(uri)!);
                var result = EntryDependencies.Capture(analysis, new WorkspaceFileProvider(store), new IncludeConfiguration(root), CancellationToken.None);
                Assert.True(result.Snapshot.IsCurrent()); Assert.NotEmpty(result.Limitations);
                Assert.DoesNotContain(analysis.HlslSemantics!.Symbols, s => s.Name == "external");
                File.WriteAllText(Path.Combine(root, "missing.hlsl"), "float created;");
                Assert.False(result.Snapshot.IsCurrent());
            }
            finally { Directory.Delete(root, true); }
        }
    }
}
