using System;

namespace ShaderLab.Workspaces
{
    internal static class DocumentUri
    {
        /// <summary>
        /// VS Code and other clients write the colon of a Windows drive as "%3A" (file:///c%3A/x.hlsl), which
        /// LSP permits, but <see cref="Uri.LocalPath"/> only recognizes a literal colon as part of a drive.
        /// </summary>
        public static string Normalize(string uri)
        {
            const string Scheme = "file:///";
            int drive = Scheme.Length;
            return OperatingSystem.IsWindows() && uri.Length > drive + 3 && uri.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase) &&
                char.IsAsciiLetter(uri[drive]) && string.Compare(uri, drive + 1, "%3A", 0, 3, StringComparison.OrdinalIgnoreCase) == 0
                ? string.Concat(uri.AsSpan(0, drive + 1), ":", uri.AsSpan(drive + 4)) : uri;
        }
    }
}
