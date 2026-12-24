using System;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Text;
using ShaderLab.Workspaces;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Features;

namespace ShaderLab.LanguageServer
{
    public enum ServerState { Created, AwaitingInitialized, Running, Shutdown, Exited }

    public sealed partial class LspServer
    {
        /// <summary>Set from ServerVersion in the project file; release builds pass the tag.</summary>
        internal static string Version { get; } =
            typeof(LspServer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

        private readonly JsonRpcConnection connection;
        private readonly TextWriter log;
        private readonly Queue<string> deferredDiagnostics = new Queue<string>();
        private readonly HashSet<string> deferredDiagnosticSet = new HashSet<string>(StringComparer.Ordinal);
        public DocumentStore Documents { get; } = new DocumentStore();
        public ServerState State { get; private set; }
        public int ExitCode { get; private set; } = 1;

        public LspServer(JsonRpcConnection connection, TextWriter log)
            : this(connection, log, new DocumentAnalysisStore()) { }

        internal LspServer(JsonRpcConnection connection, TextWriter log, DocumentAnalysisStore analyses)
        {
            this.analyses = analyses;
            analyses.Removed = uri => { dependencyCaptures.Remove(uri); capturedAnalyses.Remove(uri); };
            this.connection = connection;
            this.log = log;
            connection.BeforeDispatch = ValidateDispatch;
            connection.Register("initialize", Initialize);
            connection.Register("initialized", Initialized);
            connection.Register("shutdown", Shutdown);
            connection.Register("exit", Exit);
            connection.Register("textDocument/didOpen", Open);
            connection.Register("textDocument/didChange", Change);
            connection.Register("textDocument/didClose", Close);
            connection.Register("textDocument/documentSymbol", Symbols);
            connection.Register("textDocument/documentLink", DocumentLinks);
            connection.Register("textDocument/foldingRange", FoldingRanges);
            connection.Register("textDocument/documentHighlight", DocumentHighlights);
            connection.Register("textDocument/semanticTokens/full", SemanticTokensFull);
            connection.Register("workspace/symbol", WorkspaceSymbols);
            connection.Register("textDocument/hover", Hover);
            connection.Register("textDocument/definition", Definition);
            connection.Register("textDocument/references", References);
            connection.Register("textDocument/prepareRename", PrepareRename);
            connection.Register("textDocument/rename", Rename);
            connection.Register("textDocument/completion", Completion);
            connection.Register("textDocument/signatureHelp", SignatureHelp);
            connection.Register("workspace/didChangeConfiguration", Configure);
            connection.Register("workspace/didChangeWatchedFiles", WatchedFiles);
            connection.Register("workspace/executeCommand", ExecuteCommand);
        }

        private void ValidateDispatch(string method, bool request)
        {
            bool mustRequest = method == "workspace/executeCommand" || method == "initialize" || method == "shutdown" || method == "textDocument/documentSymbol" || method == "textDocument/documentLink" || method == "textDocument/foldingRange" || method == "textDocument/documentHighlight" || method == "textDocument/semanticTokens/full" || method == "workspace/symbol" || method == "textDocument/hover" || method == "textDocument/definition" || method == "textDocument/references" || method == "textDocument/prepareRename" || method == "textDocument/rename" || method == "textDocument/completion" || method == "textDocument/signatureHelp";
            bool mustNotify = method == "initialized" || method == "exit" || method == "workspace/didChangeConfiguration" || method == "workspace/didChangeWatchedFiles" || method.StartsWith("textDocument/did", StringComparison.Ordinal);
            if (mustRequest && !request || mustNotify && request)
            {
                throw new RpcException(-32600, "Incorrect request/notification form");
            }
            if (method == "exit") { return; }
            if (State == ServerState.Created)
            {
                if (method == "initialize") { return; }
                throw new RpcException(-32002, "Server not initialized");
            }
            if (method == "initialize") { throw new RpcException(-32600, "Server already initialized"); }
            if (State == ServerState.Shutdown || State == ServerState.Exited)
            {
                throw new RpcException(-32600, "Server has shut down");
            }
            if (State == ServerState.AwaitingInitialized && method != "initialized" && method != "shutdown")
            {
                throw new RpcException(-32002, "Waiting for initialized notification");
            }
            if (State == ServerState.Running && method == "initialized")
            {
                throw new RpcException(-32600, "Duplicate initialized notification");
            }
        }

        private Task<JsonElement> Initialize(JsonElement parameters, CancellationToken token)
        {
            RequireObject(parameters);
            // UTF-16 is LSP's mandatory fallback, even when omitted from the preference list.
            if (parameters.TryGetProperty("capabilities", out JsonElement capabilities))
            {
                RequireObject(capabilities);
                if (capabilities.TryGetProperty("workspace", out JsonElement workspace) && workspace.ValueKind == JsonValueKind.Object &&
                    workspace.TryGetProperty("didChangeWatchedFiles", out JsonElement watched) && watched.ValueKind == JsonValueKind.Object)
                {
                    supportsWatchRegistration = watched.TryGetProperty("dynamicRegistration", out JsonElement dynamicRegistration) && dynamicRegistration.ValueKind == JsonValueKind.True;
                    supportsRelativeWatchPatterns = watched.TryGetProperty("relativePatternSupport", out JsonElement relativePatterns) && relativePatterns.ValueKind == JsonValueKind.True;
                }
                if (capabilities.TryGetProperty("general", out JsonElement general))
                {
                    RequireObject(general);
                    if (general.TryGetProperty("positionEncodings", out JsonElement encodings))
                    {
                        if (encodings.ValueKind != JsonValueKind.Array) { throw new RpcInvalidParamsException(); }
                        foreach (JsonElement encoding in encodings.EnumerateArray())
                        {
                            if (encoding.ValueKind != JsonValueKind.String) { throw new RpcInvalidParamsException(); }
                        }
                        // Clients must support UTF-16 even when it is omitted from this list.
                    }
                }
            }
            if (parameters.TryGetProperty("rootUri", out JsonElement rootValue) && rootValue.ValueKind == JsonValueKind.String &&
                Uri.TryCreate(DocumentUri.Normalize(rootValue.GetString()!), UriKind.Absolute, out Uri? rootUri) && rootUri.IsFile) { workspaceRoot = rootUri.LocalPath; }
            if (parameters.TryGetProperty("initializationOptions", out JsonElement options) && options.ValueKind != JsonValueKind.Null)
            {
                ApplyConfiguration(options);
            }
            if (workspaceRoot == null && parameters.TryGetProperty("workspaceFolders", out JsonElement folders) && folders.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement folder in folders.EnumerateArray())
                { if (folder.TryGetProperty("uri", out JsonElement value) && value.ValueKind == JsonValueKind.String && Uri.TryCreate(DocumentUri.Normalize(value.GetString()!), UriKind.Absolute, out Uri? folderUri) && folderUri.IsFile && UnityEnvironment.IsProject(folderUri.LocalPath)) { workspaceRoot = folderUri.LocalPath; break; } }
            }
            RefreshEnvironment(null, token);
            State = ServerState.AwaitingInitialized;
            using JsonDocument result = JsonDocument.Parse("{\"capabilities\":{\"positionEncoding\":\"utf-16\",\"executeCommandProvider\":{\"commands\":[\"shaderlab.rescanDependencies\",\"shaderlab.referenceStatus\",\"shaderlab.definitionStatus\",\"shaderlab.environmentStatus\",\"shaderlab.setAnalysisVariant\",\"shaderlab.setAnalysisProfile\"]},\"textDocumentSync\":{\"openClose\":true,\"change\":2},\"documentSymbolProvider\":true,\"documentLinkProvider\":{\"resolveProvider\":false},\"foldingRangeProvider\":true,\"documentHighlightProvider\":true,\"semanticTokensProvider\":{\"legend\":{\"tokenTypes\":[\"namespace\",\"type\",\"struct\",\"parameter\",\"variable\",\"property\",\"function\",\"macro\",\"keyword\",\"modifier\",\"comment\"],\"tokenModifiers\":[\"declaration\",\"readonly\",\"deprecated\",\"defaultLibrary\"]},\"full\":true},\"workspaceSymbolProvider\":true,\"hoverProvider\":true,\"definitionProvider\":true,\"renameProvider\":{\"prepareProvider\":true},\"referencesProvider\":true,\"signatureHelpProvider\":{\"triggerCharacters\":[\"(\",\",\"]},\"completionProvider\":{\"resolveProvider\":false,\"triggerCharacters\":[\".\"]}},\"serverInfo\":{\"name\":\"shaderlab-ls\",\"version\":\"" + JsonEncodedText.Encode(Version) + "\"}}");
            return Task.FromResult(result.RootElement.Clone());
        }

        private async Task<JsonElement> Initialized(JsonElement parameters, CancellationToken token)
        {
            RequireObject(parameters);
            State = ServerState.Running;
            RestartIndex();
            await RegisterWatchers(token).ConfigureAwait(false);
            return default;
        }

        private Task<JsonElement> Shutdown(JsonElement parameters, CancellationToken token)
        {
            if (parameters.ValueKind != JsonValueKind.Undefined && parameters.ValueKind != JsonValueKind.Null)
            {
                throw new RpcInvalidParamsException();
            }
            State = ServerState.Shutdown;
            ClearDeferredDiagnostics();
            RetireIndex();
            RetireWatchers();
            analyses.Clear(); dependencyCaptures.Clear(); capturedAnalyses.Clear(); entryDependencies.Clear(); captureMetrics.Clear();
            return Empty();
        }

        private Task<JsonElement> Exit(JsonElement parameters, CancellationToken token)
        {
            ExitCode = State == ServerState.Shutdown ? 0 : 1;
            State = ServerState.Exited;
            ClearDeferredDiagnostics();
            RetireIndex();
            RetireWatchers();
            Documents.Clear();
            analyses.Clear(); dependencyCaptures.Clear(); capturedAnalyses.Clear(); entryDependencies.Clear(); captureMetrics.Clear();
            connection.StopRequested = true;
            return Empty();
        }

        private Task<JsonElement> Open(JsonElement parameters, CancellationToken token)
        {
            return Apply(() =>
            {
                JsonElement document = Property(parameters, "textDocument");
                string uri = UriOf(document);
                Documents.Open(uri, String(document, "languageId"), String(document, "text"), Integer(document, "version"));
                return uri;
            }, token, deferDependents: false);
        }

        private Task<JsonElement> Change(JsonElement parameters, CancellationToken token)
        {
            return Apply(() =>
            {
                JsonElement document = Property(parameters, "textDocument");
                JsonElement edits = Property(parameters, "contentChanges");
                if (edits.ValueKind != JsonValueKind.Array) { throw new RpcInvalidParamsException(); }
                List<DocumentChange> changes = new List<DocumentChange>();
                foreach (JsonElement edit in edits.EnumerateArray())
                {
                    string text = String(edit, "text");
                    if (edit.TryGetProperty("range", out JsonElement range))
                    {
                        changes.Add(new DocumentChange(text, Position(Property(range, "start")), Position(Property(range, "end"))));
                    }
                    else { changes.Add(new DocumentChange(text)); }
                }
                string uri = UriOf(document);
                Documents.Change(uri, Integer(document, "version"), changes);
                return uri;
            }, token, deferDependents: true);
        }

        private Task<JsonElement> Close(JsonElement parameters, CancellationToken token)
        {
            return Apply(() =>
            {
                string uri = UriOf(Property(parameters, "textDocument"));
                Documents.Close(uri);
                analyses.Remove(uri); dependencyCaptures.Remove(uri); capturedAnalyses.Remove(uri); entryDependencies.Remove(uri); captureMetrics.Remove(uri);
                return uri;
            }, token, deferDependents: false);
        }

        private async Task<JsonElement> Apply(Func<string> action, CancellationToken token, bool deferDependents)
        {
            string uri;
            try { uri = action(); }
            catch (Exception error) when (error is ArgumentException || error is RpcInvalidParamsException)
            {
                WriteLog("Rejected invalid document synchronization notification; document unchanged.");
                return default;
            }
            long beforeRefresh = indexGeneration;
            RefreshEnvironment(uri, token);
            if (beforeRefresh == indexGeneration) { RestartIndexCore(preserveContexts: true, changedUri: uri); }
            // Analyze before yielding: the dispatch pump serializes snapshot mutation.
            List<string> affected = new List<string>();
            if (Uri.TryCreate(uri, UriKind.Absolute, out Uri? file) && file.IsFile) { affected.AddRange(entryDependencies.AffectedBy(file.LocalPath)); }
            if (Documents.Get(uri) != null && ShouldDeferSelfDiagnostics(uri))
            {
                // Keep the dispatch pump responsive on didOpen and didChange for large/multi-include
                // Unity documents; deferredWork yields immediately to incoming semanticTokens/symbols/
                // folding/links/completion/rename frames and publishes full diagnostics once idle.
                EnqueueDeferredDiagnostic(uri);
            }
            else
            {
                await Publish(uri, token).ConfigureAwait(false);
                deferredDiagnosticSet.Remove(uri);
                await RegisterWatchers(token).ConfigureAwait(false);
            }
            foreach (string entry in affected)
            {
                if (entry == uri || Documents.Get(entry) == null) { continue; }
                if (deferDependents) { EnqueueDeferredDiagnostic(entry); }
                else
                {
                    deferredDiagnosticSet.Remove(entry);
                    await Publish(entry, token).ConfigureAwait(false);
                }
            }
            return default;
        }

        private void EnqueueDeferredDiagnostic(string uri)
        {
            if (deferredDiagnosticSet.Add(uri))
            {
                deferredDiagnostics.Enqueue(uri);
                connection.SetDeferredWork(StepDeferredDiagnosticsAsync);
            }
        }

        private void ClearDeferredDiagnostics()
        {
            deferredDiagnostics.Clear();
            deferredDiagnosticSet.Clear();
            connection.SetDeferredWork(null);
        }

        private async Task<bool> StepDeferredDiagnosticsAsync(CancellationToken token)
        {
            if (State != ServerState.Running || deferredDiagnostics.Count == 0)
            {
                ClearDeferredDiagnostics();
                return false;
            }
            string uri = deferredDiagnostics.Dequeue();
            if (deferredDiagnosticSet.Remove(uri) && Documents.Get(uri) != null)
            {
                try
                {
                    await Publish(uri, token).ConfigureAwait(false);
                    if (State == ServerState.Running) { await RegisterWatchers(token).ConfigureAwait(false); }
                }
                catch (OperationCanceledException) when (!connection.StopRequested && State == ServerState.Running)
                {
                    if (Documents.Get(uri) != null) { EnqueueDeferredDiagnostic(uri); }
                    return false;
                }
            }
            if (deferredDiagnostics.Count == 0)
            {
                connection.SetDeferredWork(null);
                return false;
            }
            return true;
        }

        private static TextPosition Position(JsonElement element)
        {
            return new TextPosition(Integer(element, "line"), Integer(element, "character"));
        }

        private static JsonElement Property(JsonElement element, string name)
        {
            RequireObject(element);
            if (!element.TryGetProperty(name, out JsonElement value)) { throw new RpcInvalidParamsException(); }
            return value;
        }

        private static string String(JsonElement element, string name)
        {
            JsonElement value = Property(element, name);
            if (value.ValueKind != JsonValueKind.String) { throw new RpcInvalidParamsException(); }
            return value.GetString()!;
        }

        private static string UriOf(JsonElement element) { return DocumentUri.Normalize(String(element, "uri")); }

        private static int Integer(JsonElement element, string name)
        {
            JsonElement value = Property(element, name);
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int result)) { throw new RpcInvalidParamsException(); }
            return result;
        }

        private static void RequireObject(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object) { throw new RpcInvalidParamsException(); }
        }

        private static Task<JsonElement> Empty() { return Task.FromResult(default(JsonElement)); }
    }
}
