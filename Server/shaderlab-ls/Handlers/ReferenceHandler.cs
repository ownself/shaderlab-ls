using System.Text.RegularExpressions;
using MediatR;
using Microsoft.Extensions.Logging;
using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using ShaderlabLS.Management;
using ShaderlabLS.Parsers;
using ShaderlabLS.Services;
using ShaderlabVS;
using Location = OmniSharp.Extensions.LanguageServer.Protocol.Models.Location;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace ShaderlabLS.Handlers;

/// <summary>
/// LSP Find References handler (gr).
///
/// Searches all ShaderLab workspace files for occurrences of the symbol
/// under cursor using ISearchService + word-boundary regex.
/// Deduplicates by filePath:line:column, excludes the cursor position,
/// and sorts: current file first → line order → alphabetical by path.
///
/// REF.1–REF.5
/// </summary>
public class ReferenceHandler :
    IJsonRpcRequestHandler<ReferenceParams, LocationContainer>,
    IRegistration<ReferenceRegistrationOptions, ReferenceCapability>
{
    private readonly ILogger<ReferenceHandler> _logger;
    private readonly ISearchService _searchService;
    private readonly BufferService _bufferService;
    private readonly Workspace _workspace;

    public ReferenceHandler(
        ILogger<ReferenceHandler> logger,
        ISearchService searchService,
        BufferService bufferService,
        Workspace workspace)
    {
        _logger = logger;
        _searchService = searchService;
        _bufferService = bufferService;
        _workspace = workspace;
    }

    /// <inheritdoc />
    public ReferenceRegistrationOptions GetRegistrationOptions(
        ReferenceCapability capability,
        ClientCapabilities clientCapabilities) => new();

    /// <summary>
    /// Main entry point. Returns all reference locations or empty container.
    /// </summary>
    public async Task<LocationContainer> Handle(
        ReferenceParams request,
        CancellationToken cancellationToken)
    {
        var uri = request.TextDocument.Uri;

        if (!_bufferService.TryGetValue(uri, out var buffer) || buffer is null)
            return new LocationContainer();

        var text = buffer.GetText();
        var filePath = Helpers.FromUri(uri);
        var position = request.Position;
        var line = buffer.GetLine(position) ?? string.Empty;
        var offset = GetLineOffset(text, position);

        // REF.2: Comment detection → early exit
        if (Utilities.IsCommentLine(line) ||
            Utilities.IsInBlockComment(text, offset))
            return new LocationContainer();

        // Get the word under cursor
        var word = SymbolParser.GetCurrentWord(text, offset);
        if (string.IsNullOrEmpty(word))
            return new LocationContainer();

        var rootPath = GetWorkspaceRoot();
        if (rootPath == null)
        {
            _logger.LogWarning("References: no workspace root available");
            return new LocationContainer();
        }

        _logger.LogDebug("References: word='{Word}' at {File}:{Line}:{Col}",
            word, filePath, position.Line, position.Character);

        // REF.2: Search across workspace with word-boundary regex
        var pattern = $@"\b{Regex.Escape(word)}\b";
        var matches = await _searchService.SearchAsync(
            pattern, rootPath, useRegex: true, cancellationToken);

        // REF.3: Deduplicate + exclude cursor position
        var cursorKey = $"{filePath}:{position.Line}:{position.Character}";
        var locations = DeduplicateAndExclude(matches, word, cursorKey);

        // REF.4: Sort
        locations = SortReferences(locations, filePath);

        _logger.LogDebug("References: {Count} occurrences of '{Word}'",
            locations.Count, word);

        return new LocationContainer(locations);
    }

    // ─── REF.3: Deduplication ─────────────────────────────────────────

    private static List<Location> DeduplicateAndExclude(
        List<SearchMatch> matches, string word, string cursorKey)
    {
        var seen = new HashSet<string>();
        var locations = new List<Location>();

        foreach (var match in matches)
        {
            var key = $"{match.FilePath}:{match.Line}:{match.Column}";
            if (key == cursorKey)
                continue;
            if (!seen.Add(key))
                continue;

            int col = match.LineText.IndexOf(word, StringComparison.Ordinal);
            if (col < 0) col = match.Column;

            locations.Add(new Location
            {
                Uri = Helpers.ToUri(match.FilePath),
                Range = new Range(match.Line, col, match.Line, col + word.Length)
            });
        }

        return locations;
    }

    // ─── REF.4: Sorting ───────────────────────────────────────────────

    private static List<Location> SortReferences(
        List<Location> locations, string currentFilePath)
    {
        return locations
            .OrderBy(loc =>
            {
                var locPath = Helpers.FromUri(loc.Uri);
                return string.Equals(locPath, currentFilePath,
                    StringComparison.OrdinalIgnoreCase) ? 0 : 1;
            })
            .ThenBy(loc => Helpers.FromUri(loc.Uri), StringComparer.OrdinalIgnoreCase)
            .ThenBy(loc => loc.Range.Start.Line)
            .ToList();
    }

    // ─── Helpers ──────────────────────────────────────────────────────

    private static int GetLineOffset(string text, Position position)
    {
        int offset = 0;
        for (int i = 0; i < position.Line && offset < text.Length; i++)
        {
            int next = text.IndexOf('\n', offset);
            if (next < 0) break;
            offset = next + 1;
        }
        return offset + position.Character;
    }

    private string? GetWorkspaceRoot()
    {
        return _workspace.Info?.RootPath is { } root && Directory.Exists(root)
            ? root
            : _workspace.Info?.RootPath;
    }
}