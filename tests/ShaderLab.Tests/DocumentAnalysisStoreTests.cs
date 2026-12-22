using System;
using System.IO;
using System.Linq;
using System.Threading;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;
using ShaderLab.Workspaces;
using Xunit;

namespace ShaderLab.Tests
{
    public sealed class DocumentAnalysisStoreTests
    {
        [Theory]
        [InlineData("hlsl", "struct S {float field;}; float f(int a); float use(S s){return s.fielx+f(1,2);}")]
        [InlineData("shaderlab", "Shader \"T\" { SubShader { Pass { HLSLPROGRAM\nstruct S {float field;}; float f(int a); float use(S s){return s.fielx+f(1,2);}\nENDHLSL\n} } }")]
        public void InvalidationReusesCompletedHostObjectsButNoEnvironmentAttachments(string language, string text)
        {
            var documents = new DocumentStore();
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "reuse." + language)).AbsoluteUri;
            documents.Open(uri, language, text, 1);
            var cache = new DocumentAnalysisStore();
            int parsed = 0, bound = 0;
            cache.HlslParsed = _ => parsed++;
            cache.HlslBound = () => bound++;
            var document = documents.Get(uri)!;
            var first = cache.GetOrAnalyze(document);
            var configuration = new IncludeConfiguration(Path.GetTempPath());
            var provider = new WorkspaceFileProvider(documents);
            EntryDependencies.Capture(first, provider, configuration, CancellationToken.None);
            var route = Assert.Single(first.RoutedEntries);
            Assert.Equal(language == "shaderlab" ? 2 : 0, DiagnosticsProvider.Build(first).Diagnostics.Count(d => d.Code == "HlslMissingField" || d.Code == "HlslArgumentCount"));
            Assert.Same(first, cache.GetOrAnalyze(document));

            cache.InvalidateAttachments(uri);
            var fresh = cache.GetOrAnalyze(document);
            AssertFreshBase(first, fresh);
            Assert.Empty(fresh.RoutedEntries); Assert.Empty(fresh.Composed); Assert.Empty(fresh.GuardedEntries);
            Assert.Null(fresh.Guarded); Assert.Null(fresh.GuardedConditions);
            EntryDependencies.Capture(fresh, provider, configuration, CancellationToken.None);
            var newRoute = Assert.Single(fresh.RoutedEntries);
            Assert.NotSame(route, newRoute); Assert.NotSame(route.Analysis, newRoute.Analysis);
            Assert.NotSame(route.Conditions, newRoute.Conditions);
            Assert.Equal(language == "shaderlab" ? 2 : 0, DiagnosticsProvider.Build(fresh).Diagnostics.Count(d => d.Code == "HlslMissingField" || d.Code == "HlslArgumentCount"));
            if (language == "hlsl")
            {
                Assert.NotSame(first.Guarded, fresh.Guarded); Assert.NotSame(first.GuardedConditions, fresh.GuardedConditions);
            }
            else
            {
                Assert.NotSame(Assert.Single(first.GuardedEntries).Analysis, Assert.Single(fresh.GuardedEntries).Analysis);
                Assert.NotSame(Assert.Single(first.GuardedEntries).Conditions, Assert.Single(fresh.GuardedEntries).Conditions);
            }
            cache.InvalidateAllAttachments();
            var disabled = cache.GetOrAnalyze(document);
            AssertFreshBase(fresh, disabled);
            Assert.Empty(disabled.RoutedEntries); Assert.Empty(disabled.Composed); Assert.Empty(disabled.GuardedEntries);
            Assert.Null(disabled.Guarded); Assert.Null(disabled.GuardedConditions);
            Assert.Equal(language == "hlsl" ? 1 : 0, parsed);
            Assert.Equal(parsed, bound);
        }

        [Fact]
        public void SnapshotChangesLanguageReopenRemoveAndClearRequireConstruction()
        {
            var documents = new DocumentStore(); const string uri = "file:///reuse.hlsl";
            documents.Open(uri, "hlsl", "float value;", 1);
            var cache = new DocumentAnalysisStore(); int parsed = 0;
            cache.HlslParsed = _ => parsed++;
            var first = cache.GetOrAnalyze(documents.Get(uri)!);
            // Equal text, URI and version are not a snapshot identity.
            documents.Close(uri); documents.Open(uri, "hlsl", "float value;", 1);
            var reopened = cache.GetOrAnalyze(documents.Get(uri)!);
            Assert.NotSame(first.Hlsl, reopened.Hlsl);
            documents.Change(uri, 2, new[] { new DocumentChange("float value;") });
            var changed = cache.GetOrAnalyze(documents.Get(uri)!);
            Assert.NotSame(reopened.Hlsl, changed.Hlsl);
            cache.Remove(uri);
            var removed = cache.GetOrAnalyze(documents.Get(uri)!);
            Assert.NotSame(changed.Hlsl, removed.Hlsl);
            cache.Clear();
            var cleared = cache.GetOrAnalyze(documents.Get(uri)!);
            Assert.NotSame(removed.Hlsl, cleared.Hlsl);
            Assert.Equal(5, parsed);
            documents.Close(uri); documents.Open(uri, "shaderlab", "float value;", 1);
            var differentLanguage = cache.GetOrAnalyze(documents.Get(uri)!);
            Assert.Null(differentLanguage.Hlsl); Assert.NotNull(differentLanguage.Parse);
        }

        [Fact]
        public void CancellationOnHitAndDuringConstructionDoesNotPublishPartialBase()
        {
            var documents = new DocumentStore(); const string uri = "file:///cancel.hlsl";
            documents.Open(uri, "hlsl", "float value;", 1);
            var cache = new DocumentAnalysisStore(); int parsed = 0, bound = 0;
            using var cancellation = new CancellationTokenSource();
            cache.HlslParsed = token => { parsed++; cancellation.Cancel(); token.ThrowIfCancellationRequested(); };
            cache.HlslBound = () => bound++;
            Assert.Throws<OperationCanceledException>(() => cache.GetOrAnalyze(documents.Get(uri)!, cancellation.Token));
            Assert.Equal(0, bound);
            cache.HlslParsed = _ => parsed++;
            var complete = cache.GetOrAnalyze(documents.Get(uri)!);
            Assert.Equal(2, parsed); Assert.Equal(1, bound);
            Assert.Throws<OperationCanceledException>(() => cache.GetOrAnalyze(documents.Get(uri)!, cancellation.Token));
            Assert.Same(complete, cache.GetOrAnalyze(documents.Get(uri)!));
            cache.InvalidateAttachments(uri);
            Assert.Throws<OperationCanceledException>(() => cache.GetOrAnalyze(documents.Get(uri)!, cancellation.Token));
            AssertFreshBase(complete, cache.GetOrAnalyze(documents.Get(uri)!));
            Assert.Equal(2, parsed); Assert.Equal(1, bound);
        }

        [Fact]
        public void CancelledCaptureCanDiscardViewAndRetryFromCompletedBase()
        {
            string uri = new Uri(Path.Combine(Path.GetTempPath(), "cancel-capture.shader")).AbsoluteUri;
            var documents = new DocumentStore();
            documents.Open(uri, "shaderlab", "Shader \"T\" {SubShader {Pass {HLSLPROGRAM\nfloat a;\nENDHLSL\n} Pass {HLSLPROGRAM\nfloat b;\nENDHLSL\n}}}", 1);
            var cache = new DocumentAnalysisStore(); var first = cache.GetOrAnalyze(documents.Get(uri)!);
            var provider = new WorkspaceFileProvider(documents); var configuration = new IncludeConfiguration(Path.GetTempPath());
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => EntryDependencies.CaptureCore(first, provider, configuration, cancellation.Token, _ => cancellation.Cancel()));
            cache.InvalidateAttachments(uri);
            var retry = cache.GetOrAnalyze(documents.Get(uri)!);
            AssertFreshBase(first, retry); Assert.Empty(retry.RoutedEntries);
            EntryDependencies.Capture(retry, provider, configuration, CancellationToken.None);
            Assert.Equal(2, retry.RoutedEntries.Count);
        }

        [Theory]
        [InlineData(64)]
        [InlineData(1)]
        [InlineData(0)]
        public async System.Threading.Tasks.Task ConfigurationAndDependencyRefreshRemainCorrectWithRetainedOrEvictedHostsOverProtocol(int capacity)
        {
            string root = Path.Combine(Path.GetTempPath(), "reuse-protocol-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string header = Path.Combine(root, "shared.hlsl"); File.WriteAllText(header, "float target;");
                string uri = new Uri(Path.Combine(root, "main.hlsl")).AbsoluteUri;
                string dependency = new Uri(header).AbsoluteUri;
                string other = new Uri(Path.Combine(root, "other.hlsl")).AbsoluteUri;
                using var input = new MemoryStream(); using var output = new MemoryStream(); using var log = new StringWriter();
                string Request(int id, string method, object? parameters) => System.Text.Json.JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters });
                string Notify(string method, object parameters) => System.Text.Json.JsonSerializer.Serialize(new { jsonrpc = "2.0", method, @params = parameters });
                object Includes() => new { projectRoot = root };
                var messages = new[] {
                    Request(1, "initialize", new { initializationOptions = new { includes = Includes() } }),
                    Notify("initialized", new {}),
                    Notify("textDocument/didOpen", new { textDocument = new { uri, languageId = "hlsl", version = 1, text = "#include \"shared.hlsl\"\nfloat use(){return target;}" } }),
                    Notify("textDocument/didOpen", new { textDocument = new { uri = other, languageId = "hlsl", version = 1, text = "float unrelated;" } }),
                    Request(2, "textDocument/hover", new { textDocument = new { uri }, position = new { line = 1, character = 21 } }),
                    Notify("textDocument/didOpen", new { textDocument = new { uri = dependency, languageId = "hlsl", version = 1, text = "int target;" } }),
                    Request(3, "textDocument/hover", new { textDocument = new { uri }, position = new { line = 1, character = 21 } }),
                    Notify("workspace/didChangeConfiguration", new { settings = new { includes = (object?)null } }),
                    Request(4, "textDocument/definition", new { textDocument = new { uri }, position = new { line = 1, character = 21 } }),
                    Notify("workspace/didChangeConfiguration", new { settings = new { includes = Includes() } }),
                    Request(5, "textDocument/hover", new { textDocument = new { uri }, position = new { line = 1, character = 21 } }),
                    Notify("textDocument/didClose", new { textDocument = new { uri = dependency } }),
                    Request(6, "textDocument/hover", new { textDocument = new { uri }, position = new { line = 1, character = 21 } }),
                    Request(7, "shutdown", null), Notify("exit", new {})
                };
                foreach (string message in messages)
                    await ShaderLab.LanguageServer.Protocol.MessageFraming.WriteAsync(input, System.Text.Encoding.UTF8.GetBytes(message), CancellationToken.None);
                input.Position = 0;
                var connection = new ShaderLab.LanguageServer.Protocol.JsonRpcConnection(input, output, log);
                var cache = new DocumentAnalysisStore(capacity, 16 * 1024 * 1024);
                var server = new ShaderLab.LanguageServer.LspServer(connection, log, cache);
                int parsed = 0, bound = 0; server.HlslParsed = _ => parsed++; server.HlslBound = () => bound++;
                await connection.RunAsync(CancellationToken.None);
                Assert.Equal(parsed, bound);
                if (capacity == 64) { Assert.Equal(3, parsed); } // each host once
                else { Assert.True(parsed > 3); }
                Assert.Equal(0, cache.RetainedCount); Assert.Equal(0, cache.RetainedHostUnits);
                output.Position = 0;
                var responses = new System.Collections.Generic.List<System.Text.Json.JsonElement>();
                byte[]? body;
                while ((body = await ShaderLab.LanguageServer.Protocol.MessageFraming.ReadAsync(output, CancellationToken.None)) != null)
                {
                    using var json = System.Text.Json.JsonDocument.Parse(body); responses.Add(json.RootElement.Clone());
                }
                System.Text.Json.JsonElement Result(int id) => responses.Single(r => r.TryGetProperty("id", out var value) && value.GetInt32() == id).GetProperty("result");
                Assert.Contains("float target", Result(2).GetRawText());
                Assert.Contains("int target", Result(3).GetRawText());
                Assert.True(responses.Count(r => r.TryGetProperty("method", out var method) && method.GetString() == "textDocument/publishDiagnostics" &&
                    r.GetProperty("params").GetProperty("uri").GetString() == uri) >= 5);
                Assert.Empty(Result(4).EnumerateArray());
                Assert.Contains("int target", Result(5).GetRawText());
                Assert.Contains("float target", Result(6).GetRawText());
                Assert.DoesNotContain(responses, r => r.TryGetProperty("error", out _));
                Assert.DoesNotContain("handler failed", log.ToString());
            }
            finally { Directory.Delete(root, true); }
        }

        private static void AssertFreshBase(DocumentAnalysis original, DocumentAnalysis fresh)
        {
            Assert.NotSame(original, fresh); Assert.Same(original.Document, fresh.Document);
            Assert.Same(original.Source, fresh.Source); Assert.Same(original.Parse, fresh.Parse);
            Assert.Same(original.Hlsl, fresh.Hlsl); Assert.Same(original.HlslSemantics, fresh.HlslSemantics);
            Assert.Same(original.EntryPlans, fresh.EntryPlans); Assert.Same(original.EmbeddedHlsl, fresh.EmbeddedHlsl);
            foreach (var pair in original.EmbeddedHlsl.Zip(fresh.EmbeddedHlsl))
            { Assert.Same(pair.First.Parse, pair.Second.Parse); Assert.Same(pair.First.Semantics, pair.Second.Semantics); }
            Assert.NotSame(original.Composed, fresh.Composed); Assert.NotSame(original.RoutedEntries, fresh.RoutedEntries);
            Assert.NotSame(original.GuardedEntries, fresh.GuardedEntries);
        }
    }
}
