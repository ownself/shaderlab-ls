namespace ShaderlabLS;

/// <summary>
/// LSP settings model for the "shaderlab" configuration section.
/// Populated from client settings (e.g., Neovim lspconfig settings table).
/// </summary>
public class ServerOptions
{
    /// <summary>
    /// Code completion feature toggles.
    /// </summary>
    public CompletionOptions Completion { get; set; } = new();

    /// <summary>
    /// Analysis feature toggles.
    /// </summary>
    public AnalysisOptions Analysis { get; set; } = new();

    /// <summary>
    /// Engine integration settings (e.g., Unity Editor path for CGIncludes).
    /// </summary>
    public EngineOptions Engine { get; set; } = new();

    /// <summary>
    /// Search settings (cross-file ripgrep / built-in fallback).
    /// </summary>
    public SearchOptions Search { get; set; } = new();

    /// <summary>
    /// Symbol index settings (workspace scan / parallelism / file filters).
    /// </summary>
    public IndexOptions Index { get; set; } = new();
}

public class CompletionOptions
{
    /// <summary>Enable HLSL built-in function/type completions.</summary>
    public bool Basic { get; set; } = true;

    /// <summary>Enable Unity built-in completions.</summary>
    public bool Unity { get; set; } = true;

    /// <summary>Enable URP-specific completions.</summary>
    public bool Urp { get; set; } = true;

    /// <summary>Include words from the current document in completions.</summary>
    public bool Word { get; set; } = false;
}

public class AnalysisOptions
{
    /// <summary>Enable semantic analysis (unused variable detection, type inference).</summary>
    public bool Semantic { get; set; } = true;
}

public class EngineOptions
{
    /// <summary>
    /// Path to Unity Editor executable.
    /// When set, enables dynamic CGIncludes parsing at startup.
    /// </summary>
    public string? UnityEditorPath { get; set; }
}

public class SearchOptions
{
    /// <summary>
    /// Custom path to ripgrep executable.
    /// Overrides RG_PATH env var and PATH lookup.
    /// </summary>
    public string? RgPath { get; set; }

    /// <summary>
    /// Search timeout in seconds. Default 30.
    /// Applies to each rg invocation; the built-in fallback has no timeout
    /// (it processes files sequentially and honours the CancellationToken).
    /// </summary>
    public int TimeoutSeconds { get; set; } = 30;
}

public class IndexOptions
{
    /// <summary>
    /// Skip files larger than this size (bytes) during index building. Default 512000 (500KB).
    /// Large files are typically generated/bundled code and not useful for symbol search.
    /// Set to 0 to disable size filtering.
    /// </summary>
    public int MaxFileSizeBytes { get; set; } = 512000;

    /// <summary>
    /// Maximum degree of parallelism during index building.
    /// Default: Environment.ProcessorCount.
    /// Set to 1 for deterministic ordering (debugging).
    /// </summary>
    public int MaxParallelism { get; set; } = Environment.ProcessorCount;
}