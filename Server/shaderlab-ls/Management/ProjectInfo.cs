using OmniSharp.Extensions.LanguageServer.Protocol;

namespace ShaderlabLS.Management;

/// <summary>
/// Represents detected project root information.
/// In Phase 1, this simply stores the root directory derived from the first opened file.
/// Later phases can enhance this with Unity project detection (Assets/, ProjectSettings/).
/// </summary>
public class ProjectInfo
{
    public string RootPath { get; }

    private ProjectInfo(string rootPath)
    {
        RootPath = rootPath;
    }

    /// <summary>
    /// Derive a project root from a document URI.
    /// Strategy: walk up from the file directory looking for known Unity project markers
    /// (Assets/ + ProjectSettings/), falling back to the directory of the opened file.
    /// </summary>
    public static ProjectInfo? Find(DocumentUri uri)
    {
        string path = Helpers.FromUri(uri);

        if (!File.Exists(path))
            return null;

        string? current = Path.GetDirectoryName(path);
        if (current == null)
            return null;

        string root = Directory.GetDirectoryRoot(current);

        // Walk up looking for Unity project markers
        while (current != null && current.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            if (Directory.Exists(Path.Combine(current, "Assets")) &&
                Directory.Exists(Path.Combine(current, "ProjectSettings")))
            {
                return new ProjectInfo(current);
            }
            current = Path.GetDirectoryName(current);
        }

        // Fallback: use the file's immediate directory
        current = Path.GetDirectoryName(path);
        return current != null ? new ProjectInfo(current) : null;
    }
}