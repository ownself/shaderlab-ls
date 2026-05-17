using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace ShaderlabLS;

/// <summary>
/// General-purpose utility methods for URI conversion, text splitting, and position helpers.
/// </summary>
public static class Helpers
{
    /// <summary>
    /// Split text into words using ShaderLab/HLSL delimiters.
    /// </summary>
    public static string[] GetWords(string text)
    {
        return text.Split(
            new char[]
            {
                '{', '}', ' ', '\t', '(', ')', '[', ']',
                '+', '-', '*', '/', '%', '^', '>', '<', ':',
                '.', ';', '"', '\'', '?', '\\', '&', '|', '`', '$', '#', ','
            },
            StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>
    /// Convert a file path to a DocumentUri.
    /// </summary>
    public static DocumentUri ToUri(string fileName) => DocumentUri.File(fileName);

    /// <summary>
    /// Convert a DocumentUri to a normalized file system path.
    /// </summary>
    public static string FromUri(DocumentUri uri) =>
        uri.GetFileSystemPath().Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);

    /// <summary>
    /// Create a zero-width Range at the given (line, column).
    /// </summary>
    public static Range ToRange(int line, int column) =>
        new() { Start = new Position(line, column), End = new Position(line, column) };

    /// <summary>
    /// Create a Position from (line, column).
    /// </summary>
    public static Position ToPosition(int line, int column) => new(line, column);

    /// <summary>
    /// Create a Range spanning from (startLine, startCol) to (endLine, endCol).
    /// </summary>
    public static Range ToRange(int startLine, int startCol, int endLine, int endCol) =>
        new() { Start = new Position(startLine, startCol), End = new Position(endLine, endCol) };
}