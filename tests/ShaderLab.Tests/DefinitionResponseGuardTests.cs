using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.LanguageServer;
using ShaderLab.LanguageServer.Protocol;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class DefinitionResponseGuardTests
    {
        [Theory]
        [InlineData("dependency", false)] [InlineData("missing", false)]
        [InlineData("reopen", false)] [InlineData("version", false)]
        [InlineData("configuration", false)] [InlineData("profile", false)]
        [InlineData("dependency", true)] [InlineData("cancel", true)]
        [InlineData("resourceCancel", false)] [InlineData("resourceCancel", true)]
        [InlineData("dependency", false, "Macro")] [InlineData("dependency", true, "Macro")]
        [InlineData("dependency", false, "Type")] [InlineData("dependency", true, "Type")]
        [InlineData("cancel", true, "Macro")] [InlineData("cancel", true, "Type")]
        [InlineData("consumerClose", false, "Context")] [InlineData("consumerReopen", true, "Context")]
        [InlineData("consumerChange", false, "Context")] [InlineData("reopen", true, "Context")]
        [InlineData("dependency", false, "Context")] [InlineData("cancel", true, "Context")]
        [InlineData("version", false, "OwnedLocal")] [InlineData("version", true, "OwnedLocal")]
        [InlineData("reopen", false, "OwnedLocal")] [InlineData("reopen", true, "OwnedLocal")]
        [InlineData("configuration", false, "OwnedLocal")] [InlineData("configuration", true, "OwnedLocal")]
        [InlineData("cancel", false, "OwnedLocal")] [InlineData("cancel", true, "OwnedLocal")]
        [InlineData("dependency", false, "MacroLocal")] [InlineData("dependency", true, "MacroLocal")]
        [InlineData("missing", false, "MacroLocal")] [InlineData("missing", true, "MacroLocal")]
        [InlineData("reopen", false, "MacroLocal")] [InlineData("reopen", true, "MacroLocal")]
        [InlineData("version", false, "MacroLocal")] [InlineData("version", true, "MacroLocal")]
        [InlineData("configuration", false, "MacroLocal")] [InlineData("configuration", true, "MacroLocal")]
        [InlineData("profile", false, "MacroLocal")] [InlineData("profile", true, "MacroLocal")]
        [InlineData("cancel", false, "MacroLocal")] [InlineData("cancel", true, "MacroLocal")]
        [InlineData("dependency", false, "PhysicalHover")] [InlineData("missing", false, "PhysicalHover")]
        [InlineData("reopen", false, "PhysicalHover")] [InlineData("configuration", false, "PhysicalHover")]
        [InlineData("profile", false, "PhysicalHover")] [InlineData("cancel", false, "PhysicalHover")]
        [InlineData("dependency", false, "PhysicalGlobalHover")]
        [InlineData("bufferHead", false, "Buffer")] [InlineData("bufferHead", true, "Buffer")]
        [InlineData("bufferHead", false, "BufferHover")]
        [InlineData("metadata", false, "Buffer")] [InlineData("metadata", true, "Buffer")]
        [InlineData("metadata", false, "BufferHover")]
        [InlineData("cancel", false, "Buffer")] [InlineData("cancel", true, "Buffer")]
        [InlineData("cancel", false, "BufferHover")]
        [InlineData("summaryHead", false, "MacroTail")]
        [InlineData("summaryHead", true, "MacroTail")]
        [InlineData("dependentHead", false, "MacroTail")]
        [InlineData("dependentHead", true, "MacroTail")]
        [InlineData("missing", false, "MacroTail")]
        [InlineData("missing", true, "MacroTail")]
        [InlineData("reopen", false, "MacroTail")]
        [InlineData("reopen", true, "MacroTail")]
        [InlineData("configuration", false, "MacroTail")]
        [InlineData("configuration", true, "MacroTail")]
        [InlineData("cancel", false, "MacroTail")]
        [InlineData("cancel", true, "MacroTail")]
        [InlineData("summaryHead", false, "MacroArgument")]
        [InlineData("summaryHead", true, "MacroArgument")]
        [InlineData("dependentHead", false, "MacroArgument")]
        [InlineData("dependentHead", true, "MacroArgument")]
        [InlineData("reopen", false, "MacroArgument")]
        [InlineData("reopen", true, "MacroArgument")]
        [InlineData("configuration", false, "MacroArgument")]
        [InlineData("configuration", true, "MacroArgument")]
        [InlineData("cancel", false, "MacroArgument")]
        [InlineData("cancel", true, "MacroArgument")]
        [InlineData("summaryHead", false, "VectorOrigin")] [InlineData("summaryHead", true, "GlobalTail")]
        [InlineData("dependentHead", true, "VectorOrigin")] [InlineData("dependentHead", false, "GlobalTail")]
        [InlineData("missing", false, "VectorOrigin")] [InlineData("missing", true, "GlobalTail")]
        [InlineData("reopen", true, "VectorOrigin")] [InlineData("reopen", false, "GlobalTail")]
        [InlineData("configuration", false, "VectorOrigin")] [InlineData("configuration", true, "GlobalTail")]
        [InlineData("cancel", true, "VectorOrigin")] [InlineData("cancel", false, "GlobalTail")]
        public async Task ProductionDefinitionAndStatusCheckFreshnessInsideOutputGate(string race, bool status, string kind = "Function")
        {
            string root = Path.Combine(Path.GetTempPath(), "definition-response-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
            string header = Path.Combine(root, "header.hlsl");
            bool resourceCancel = race == "resourceCancel";
            bool summarizedWrapper = kind == "MacroTail" || kind == "MacroArgument" || kind == "VectorOrigin" || kind == "GlobalTail";
            string expectedOutcome = kind == "VectorOrigin" ? "PotentialPhysicalReceiverOrigin" : kind == "GlobalTail" ? "PotentialPhysicalGlobal" : kind == "MacroArgument" ? "PotentialMacroArgumentOrigin" : "PotentialMacroTailOrigin";
            File.WriteAllText(header, kind == "Context" ? "" : resourceCancel ? string.Concat(System.Linq.Enumerable.Repeat("#if A\n", 65)) + "float target();\n" + string.Concat(System.Linq.Enumerable.Repeat("#endif\n", 65)) : kind == "Macro" ? "#define target(x) x" : kind == "Type" ? "struct target { float x; };" : "float target();");
            if (kind == "MacroLocal") { File.WriteAllText(header, "#if A\n#define WRAP(n,p) Output n(p)\n#else\n#define WRAP(n,p) half4 n(p):SV_TARGET\n#endif\n"); }
            if (summarizedWrapper) { File.WriteAllText(header, "#define WRAP(n,p) Output n(p)\n#define PREFIX(x) float unmodeled;\n#define SNOW(x) C(x);\n#define LIGHT(x,c) if(Q()){float shadow=1; c=C(x);}else{c=C(x);}\n#define OTHER 0\n"); }
            bool buffer = kind == "Buffer" || kind == "BufferHover";
            bool hover = kind == "PhysicalHover" || kind == "PhysicalGlobalHover" || kind == "BufferHover";
            if (hover) { File.WriteAllText(header, "#define WRAP(n,p) float n(p)\nstruct S{float field;};float global;"); }
            string uri = new Uri(Path.Combine(root, summarizedWrapper ? "host.shader" : "host.hlsl")).AbsoluteUri;
            string text = "#error failed\n#include \"header.hlsl\"\n#include \"missing.hlsl\"\n" + (kind == "Context" ? "#define REF target" : kind == "Type" ? "target value;" : "float use(){return target();}");
            if (kind == "MacroLocal") { text = "#error unrelated\n#include \"header.hlsl\"\n#include \"missing.hlsl\"\nWRAP(frag, float input){return input; OPAQUE(input) NEXT(input);}"; }
            if (summarizedWrapper)
            {
                // Preprocessing caps conditional nesting at32; physical lexing permits64.
                // Close every group before the wrapper so its written header is unconditional.
                string pressure = string.Concat(Enumerable.Repeat("#if 1\n", 33)) + string.Concat(Enumerable.Repeat("#endif\n", 33));
                // Strict processing skips the false branch; exploratory written-include
                // discovery still captures its failed read for the missing-create race.
                // Embedded Program routing matches the real host; standalone HLSL
                // can retain a compatibility baseline despite the strict budget failure.
                text = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n#include \"header.hlsl\"\n" + pressure + "\n#if 0\n#include \"missing.hlsl\"\n#endif\nWRAP(f,float input){PREFIX(input);float color=1;SNOW(input) LIGHT(input,color);return color;}\nENDHLSL\n} } }";
            }
            if (kind == "VectorOrigin") { text = text.Replace("float color=1", "float4 color=1").Replace("return color;", "return color.rgb;"); }
            if (kind == "GlobalTail") { text = text.Replace("WRAP(f,float input)", "uniform int HEIGHTFOG;WRAP(f,float input)").Replace("return color;", "return HEIGHTFOG;"); }
            if (kind == "OwnedLocal") { text = "#error unrelated\n\n\nfloat use(float input){return input;}"; }
            if (hover) { text = "#error unrelated\n#include \"header.hlsl\"\n#include \"missing.hlsl\"\nWRAP(f,S receiver){return " + (kind == "PhysicalHover" ? "receiver.field" : "global") + ";}"; }
            if (buffer)
            {
                Directory.CreateDirectory(Path.Combine(root, "Packages"));
                File.WriteAllText(Path.Combine(root, "Packages", "manifest.json"), "{\"dependencies\":{}}");
                File.WriteAllText(header, "#define WRAP(n,p) float n(p)\n#define CBUFFER_START(n) cbuffer n {\n#define CBUFFER_END };\nCBUFFER_START(B)\nfloat value;\nCBUFFER_END\n");
                text = "#error unrelated\n#include \"header.hlsl\"\n#include \"Packages/absent/file.hlsl\"\nWRAP(f,float input){return value;}";
            }
            string consumerUri = new Uri(Path.Combine(root, "consumer.shader")).AbsoluteUri;
            string consumerText = "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\n#include \"host.hlsl\"\n#define target 1\nENDHLSL } } }";
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var input = new OrderedDispatchProtocolTests.Wire(); using var output = new GateOutput();
            var connection = new JsonRpcConnection(input, output, TextWriter.Null); var server = new LspServer(connection, TextWriter.Null);
            int id = 0;
            async Task Send(string method, object parameters, int? request = null)
            {
                string json = request.HasValue ? JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters, id = request.Value }) : JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters });
                await MessageFraming.WriteAsync(input, Encoding.UTF8.GetBytes(json), timeout.Token);
            }
            async Task<JsonElement> Read(int request)
            {
                while (true) { using var json = JsonDocument.Parse((await MessageFraming.ReadAsync(output.Wire, timeout.Token))!); if (json.RootElement.TryGetProperty("id", out var found) && found.GetInt32() == request) { return json.RootElement.Clone(); } }
            }
            async Task<JsonElement> Request(string method, object parameters) { int request = ++id; await Send(method, parameters, request); return await Read(request); }
            int queryLine = 3;
            int queryCharacter = buffer ? 27 : hover ? (kind == "PhysicalHover" ? 35 : 26) : kind == "MacroLocal" ? 31 : kind == "OwnedLocal" ? 30 : kind == "Context" ? 13 : kind == "Type" ? 1 : 20;
            if (summarizedWrapper)
            {
                int use = kind == "MacroArgument"
                    ? text.IndexOf("color", text.IndexOf("LIGHT(input,", StringComparison.Ordinal), StringComparison.Ordinal)
                    : kind == "VectorOrigin" ? text.LastIndexOf("rgb", StringComparison.Ordinal)
                    : kind == "GlobalTail" ? text.LastIndexOf("HEIGHTFOG", StringComparison.Ordinal)
                    : text.LastIndexOf("return color", StringComparison.Ordinal) + "return ".Length;
                queryLine = text.AsSpan(0, use).Count('\n');
                queryCharacter = use - text.LastIndexOf('\n', use) - 1;
            }
            object query = new { textDocument = new { uri }, position = new { line = queryLine, character = queryCharacter } };
            string method = hover ? "textDocument/hover" : status ? "workspace/executeCommand" : "textDocument/definition";
            object parameters = status ? new { command = "shaderlab.definitionStatus", arguments = new[] { query } } : query;
            Task run = connection.RunAsync(timeout.Token); Task? occupying = null; Task? profile = null;
            try
            {
                await Request("initialize", new { initializationOptions = new { includes = new { projectRoot = root } } }); await Send("initialized", new { });
                // Direct store admission avoids idle diagnostic preprocessing, exercising the
                // physical fast path with no retained strict attachment.
                if (kind == "OwnedLocal" || summarizedWrapper) { server.Documents.Open(uri, summarizedWrapper ? "shaderlab" : "hlsl", text, 1); }
                else { await Send("textDocument/didOpen", new { textDocument = new { uri, languageId = "hlsl", version = 1, text } }); }
                if (kind == "Context") { await Send("textDocument/didOpen", new { textDocument = new { uri = consumerUri, languageId = "shaderlab", version = 1, text = consumerText } }); }
                if (summarizedWrapper)
                {
                    // Prove the intended route for definition as well as status races,
                    // before installing the prepared-response hook.
                    var route = (await Request("workspace/executeCommand", new { command = "shaderlab.definitionStatus", arguments = new[] { query } })).GetProperty("result");
                    Assert.Equal("BudgetExceeded", route.GetProperty("semanticStatus").GetString());
                    Assert.Equal(expectedOutcome, route.GetProperty("outcome").GetString());
                    Assert.Equal(2, route.GetProperty("statementEffects").GetArrayLength());
                    Assert.Contains(route.GetProperty("gaps").EnumerateArray(), g => g.GetProperty("kind").GetString() == "UnmodeledPhysicalPrefixMacro");
                }
                var first = (await Request(method, parameters)).GetProperty("result");
                if (status)
                {
                    Assert.Equal("Exploratory", first.GetProperty("mode").GetString()); Assert.Equal(resourceCancel ? 0 : 1, first.GetProperty("candidateCount").GetInt32());
                    if (resourceCancel) { Assert.Equal("ResourceLimit", first.GetProperty("outcome").GetString()); }
                    if (kind == "MacroLocal")
                    {
                        Assert.Equal("ExploratoryPotentialMacroFunctionLocal", first.GetProperty("outcome").GetString());
                        Assert.Equal(2, first.GetProperty("macroHeads").GetArrayLength());
                        Assert.Contains(first.GetProperty("gaps").EnumerateArray(), g => g.GetProperty("kind").GetString() == "OpaqueMacroBodySuffix");
                    }
                    if (summarizedWrapper)
                    {
                        Assert.Equal(expectedOutcome, first.GetProperty("outcome").GetString());
                        Assert.Equal(2, first.GetProperty("statementEffects").GetArrayLength());
                        Assert.Contains(first.GetProperty("gaps").EnumerateArray(), g => g.GetProperty("kind").GetString() == "UnmodeledPhysicalPrefixMacro");
                    }
                    if (kind == "OwnedLocal")
                    {
                        Assert.Equal("OwnedFunctionLocal", first.GetProperty("outcome").GetString());
                        Assert.Equal("NotRequested", first.GetProperty("semanticStatus").GetString());
                    }
                }
                else if (hover) { Assert.Contains("Potential physical written declarations", first.GetProperty("contents").GetProperty("value").GetString()); }
                else if (resourceCancel) { Assert.Empty(first.EnumerateArray()); }
                else { Assert.Single(first.EnumerateArray()); }
                var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var cancellationObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Action<CancellationToken> onPrepared = requestToken => { requestToken.Register(() => cancellationObserved.TrySetResult()); prepared.TrySetResult(); };
                if (hover) { server.HoverResponsePrepared = onPrepared; } else { server.DefinitionResponsePrepared = onPrepared; }
                output.Armed = true; using var notification = JsonDocument.Parse("{}"); occupying = connection.NotifyAsync("test/occupy", notification.RootElement, timeout.Token);
                await output.Entered.Task.WaitAsync(timeout.Token);
                int request = ++id; await Send(method, parameters, request); await prepared.Task.WaitAsync(timeout.Token);
                switch (race)
                {
                    case "summaryHead":
                    case "dependentHead":
                        var tailStamp = File.GetLastWriteTimeUtc(header);
                        File.WriteAllText(header, File.ReadAllText(header).Replace(race == "summaryHead" ? "C(x);" : "OTHER", race == "summaryHead" ? "x;   " : "C    ", StringComparison.Ordinal));
                        File.SetLastWriteTimeUtc(header, tailStamp); break;
                    case "bufferHead":
                        var oldStamp = File.GetLastWriteTimeUtc(header);
                        File.WriteAllText(header, File.ReadAllText(header).Replace("cbuffer n {", "invalid n {", StringComparison.Ordinal));
                        File.SetLastWriteTimeUtc(header, oldStamp); break;
                    case "metadata": File.WriteAllText(Path.Combine(root, "Packages", "manifest.json"), "{\"dependencies\":{\"absent\":\"1.0.0\"}}"); break;
                    case "consumerClose": server.Documents.Close(consumerUri); break;
                    case "consumerReopen": server.Documents.Close(consumerUri); server.Documents.Open(consumerUri, "shaderlab", consumerText, 1); break;
                    case "consumerChange": server.Documents.Change(consumerUri, 2, Array.Empty<ShaderLab.Workspaces.DocumentChange>()); break;
                    case "dependency": var stamp = File.GetLastWriteTimeUtc(header); File.WriteAllText(header, hover ? File.ReadAllText(header).Replace("float n(p)", "float n() ", StringComparison.Ordinal) : "float edited();"); File.SetLastWriteTimeUtc(header, stamp); break;
                    case "missing": File.WriteAllText(Path.Combine(root, "missing.hlsl"), "float target(int x);"); break;
                    case "reopen": server.Documents.Close(uri); server.Documents.Open(uri, summarizedWrapper ? "shaderlab" : "hlsl", text, 1); break;
                    case "version":
                        server.Documents.Change(uri, 2, kind == "OwnedLocal" ?
                            new[] { new ShaderLab.Workspaces.DocumentChange(text.Replace("float input", "float edited")) } :
                            Array.Empty<ShaderLab.Workspaces.DocumentChange>());
                        break;
                    case "configuration": using (var settings = JsonDocument.Parse("{\"diagnostics\":false}")) { server.ApplyConfiguration(settings.RootElement); } break;
                    case "profile": using (var command = JsonDocument.Parse("{\"arguments\":[\"vulkan\"]}")) { profile = server.SetAnalysisProfile(command.RootElement, timeout.Token); } break;
                    case "resourceCancel":
                    case "cancel": await Send("$/cancelRequest", new { id = request }); server.Documents.Close(uri); break;
                }
                if (race == "cancel" || resourceCancel) { await cancellationObserved.Task.WaitAsync(timeout.Token); }
                output.Release.TrySetResult(); await occupying; if (profile != null) { await profile; }
                var response = await Read(request); Assert.Equal(race == "cancel" || resourceCancel ? -32800 : -32801, response.GetProperty("error").GetProperty("code").GetInt32());
                server.DefinitionResponsePrepared = null;
                Assert.True((await Request("workspace/executeCommand", new { command = "shaderlab.environmentStatus", arguments = Array.Empty<object>() })).TryGetProperty("result", out _));
                Assert.Equal(-32602, (await Request("workspace/executeCommand", new { command = "shaderlab.definitionStatus", arguments = Array.Empty<object>() })).GetProperty("error").GetProperty("code").GetInt32());
            }
            finally { server.HoverResponsePrepared = null; server.DefinitionResponsePrepared = null; output.Release.TrySetResult(); input.Complete(); if (occupying != null) { await occupying; } await run.WaitAsync(timeout.Token); Directory.Delete(root, true); }
        }
        private sealed class GateOutput : Stream
        {
            internal OrderedDispatchProtocolTests.Wire Wire { get; } = new();
            internal bool Armed { get; set; }
            internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            { if (Armed) { Armed = false; Entered.SetResult(); await Release.Task.WaitAsync(cancellationToken); } await Wire.WriteAsync(buffer, cancellationToken); }
            public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
            public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }
    }
}
