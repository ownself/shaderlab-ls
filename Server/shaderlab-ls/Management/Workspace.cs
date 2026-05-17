using OmniSharp.Extensions.LanguageServer.Protocol;

namespace ShaderlabLS.Management;

/// <summary>
/// Workspace aggregates buffer management and project information.
/// </summary>
public class Workspace
{
    private readonly BufferService _bufferService = new();
    private ProjectInfo? _info;

    /// <summary>
    /// Thread-safe document buffer manager.
    /// </summary>
    public BufferService BufferService => _bufferService;

    /// <summary>
    /// Detected project root info (populated on first document open).
    /// </summary>
    public ProjectInfo? Info => _info;

    /// <summary>
    /// Initialize workspace state from the first opened document URI.
    /// </summary>
    public void Init(DocumentUri uri)
    {
        _info ??= ProjectInfo.Find(uri);
    }
}