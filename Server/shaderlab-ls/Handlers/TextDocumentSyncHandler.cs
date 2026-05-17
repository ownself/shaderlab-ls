using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using OmniSharp.Extensions.LanguageServer.Protocol.Server.Capabilities;
using ShaderlabLS.Analysis;
using Workspace = ShaderlabLS.Management.Workspace;

namespace ShaderlabLS.Handlers;

/// <summary>
/// Handles textDocument/didOpen, didChange, didClose, didSave.
/// Phase 1 uses Full sync for simplicity; Incremental sync can be added later.
/// </summary>
public class TextDocumentSyncHandler : TextDocumentSyncHandlerBase
{
    private readonly ILogger<TextDocumentSyncHandler> _logger;
    private readonly ILanguageServerConfiguration _configuration;
    private readonly Workspace _workspace;
    private readonly SemanticAnalyzer _analyzer;
    private readonly DocumentSelector _documentSelector;

    public TextDocumentSyncHandler(
        ILogger<TextDocumentSyncHandler> logger,
        ILanguageServerConfiguration configuration,
        DocumentSelector documentSelector,
        Workspace workspace,
        SemanticAnalyzer analyzer)
    {
        _logger = logger;
        _configuration = configuration;
        _documentSelector = documentSelector;
        _workspace = workspace;
        _analyzer = analyzer;
    }

    /// <summary>
    /// Handle document open: add buffer and initialize workspace.
    /// </summary>
    public override async Task<Unit> Handle(DidOpenTextDocumentParams notification, CancellationToken token)
    {
        DocumentUri uri = notification.TextDocument.Uri;

        // Load scoped configuration for this document
        var config = await _configuration.GetScopedConfiguration(uri, token);
        var section = config.GetSection("shaderlab");
        var options = ReadOptions(section);

        string text = notification.TextDocument.Text;
        _workspace.Init(uri);
        _workspace.BufferService.Add(uri, text);

        _analyzer.OnDocumentChanged(uri, text);

        _logger.LogDebug("didOpen: {Path}", uri.Path);
        return Unit.Value;
    }

    /// <summary>
    /// Handle document change: apply full or incremental updates.
    /// </summary>
    public override Task<Unit> Handle(DidChangeTextDocumentParams notification, CancellationToken token)
    {
        var uri = notification.TextDocument.Uri;

        foreach (var change in notification.ContentChanges)
        {
            if (change.Range != null)
            {
                // Incremental change (won't be used in Phase 1 Full sync, but implemented for future)
                _workspace.BufferService.ApplyIncrementalChange(uri, change.Range, change.Text);
            }
            else
            {
                // Full document sync
                _workspace.BufferService.ApplyFullChange(uri, change.Text);
            }
        }

        // SEM.7: Trigger debounced semantic analysis
        if (_workspace.BufferService.TryGetValue(uri, out var updatedBuffer) && updatedBuffer != null)
            _analyzer.OnDocumentChanged(uri, updatedBuffer.GetText());

        return Unit.Task;
    }

    /// <summary>
    /// Handle document close: remove buffer.
    /// </summary>
    public override Task<Unit> Handle(DidCloseTextDocumentParams notification, CancellationToken token)
    {
        // Dispose scoped configuration if exists
        if (_configuration.TryGetScopedConfiguration(notification.TextDocument.Uri, out var disposable))
            disposable.Dispose();

        DocumentUri uri = notification.TextDocument.Uri;
        _workspace.BufferService.Remove(uri);

        _analyzer.OnDocumentClosed(uri);

        _logger.LogDebug("didClose: {Path}", uri.Path);
        return Unit.Task;
    }

    /// <summary>
    /// Handle document save. Phase 1: placeholder (no action).
    /// Future: trigger incremental re-parse / diagnostics.
    /// </summary>
    public override Task<Unit> Handle(DidSaveTextDocumentParams notification, CancellationToken token)
    {
        _logger.LogDebug("didSave: {Path}", notification.TextDocument.Uri.Path);
        return Unit.Task;
    }

    /// <summary>
    /// Register with Full sync mode and our document selector.
    /// </summary>
    protected override TextDocumentSyncRegistrationOptions CreateRegistrationOptions(
        SynchronizationCapability capability,
        ClientCapabilities clientCapabilities) => new()
        {
            DocumentSelector = _documentSelector,
            Change = TextDocumentSyncKind.Full,
            Save = new SaveOptions { IncludeText = false }
        };

    /// <summary>
    /// All documents handled by this server use the "shaderlab" language ID.
    /// </summary>
    public override TextDocumentAttributes GetTextDocumentAttributes(DocumentUri uri)
    {
        const string languageId = "shaderlab";
        return new TextDocumentAttributes(uri, uri.Scheme ?? "file", languageId);
    }

    /// <summary>
    /// Read ServerOptions from configuration section without relying on Microsoft.Extensions.Configuration.Binder.
    /// </summary>
    private static ServerOptions ReadOptions(IConfigurationSection section)
    {
        return new ServerOptions
        {
            Completion = new CompletionOptions
            {
                Basic = GetBool(section, "Completion:Basic", true),
                Unity = GetBool(section, "Completion:Unity", true),
                Urp = GetBool(section, "Completion:Urp", true),
                Word = GetBool(section, "Completion:Word", false)
            },
            Analysis = new AnalysisOptions
            {
                Semantic = GetBool(section, "Analysis:Semantic", true)
            },
            Engine = new EngineOptions
            {
                UnityEditorPath = section["Engine:UnityEditorPath"]
            }
        };
    }

    private static bool GetBool(IConfiguration section, string key, bool defaultValue)
    {
        var value = section[key];
        if (value == null) return defaultValue;
        return bool.TryParse(value, out var result) ? result : defaultValue;
    }
}