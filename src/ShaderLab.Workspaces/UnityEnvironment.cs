using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace ShaderLab.Workspaces
{
    // No unbounded directory enumeration: callers supply at most 32 installation roots or editor executables,
    // or opt into bounded Unity Hub version-path probing (still verified strictly by executable metadata).
    public static class UnityEnvironment
    {
        public static bool IsProject(string root) => Directory.Exists(Path.Combine(root, "Assets")) &&
            Directory.Exists(Path.Combine(root, "Packages")) && File.Exists(Path.Combine(root, "ProjectSettings", "ProjectVersion.txt"));

        public static string? FindProject(string path, CancellationToken token = default)
        {
            string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
            for (int depth = 0; directory != null && depth < 128; depth++, directory = Path.GetDirectoryName(directory))
            { token.ThrowIfCancellationRequested(); if (IsProject(directory)) { return WorkspaceFileProvider.Normalize(directory); } }
            return null;
        }

        public static bool Owns(string root, string path) => WorkspaceFileProvider.PathComparer.Equals(root, path) ||
            path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

        public static string? ParseVersion(string value) => ParseMetadata(value)?.version;

        private static (string version, string? revision)? ParseMetadata(string value)
        {
            // A bounded opaque vendor suffix is part of the identity, never a stock-version fallback.
            // Only a well-formed hexadecimal revision is separated from ProductVersion.
            if (value.Length > 160) { return null; }
            Match match = Regex.Match(value,
                @"\A(?<version>[0-9]{1,4}\.[0-9]{1,3}\.[0-9]{1,4}[abfp][0-9]{1,4}(?:[A-Za-z][A-Za-z0-9.\-]{0,95})?)(?: \((?<revision>[0-9a-fA-F]{1,40})\)|_(?<revision>[0-9a-fA-F]{1,40}))?\z",
                RegexOptions.CultureInvariant);
            return match.Success ? (match.Groups["version"].Value,
                match.Groups["revision"].Success ? match.Groups["revision"].Value : null) : null;
        }

        public static string NormalizeEditorExecutable(string editor)
        {
            string normalized = WorkspaceFileProvider.Normalize(editor);
            string fileName = Path.GetFileName(normalized);

            // Explicit executable or macOS .app bundle
            if (WorkspaceFileProvider.PathComparer.Equals(fileName, "Unity.exe")) { return normalized; }
            if (fileName.Equals("Unity.app", StringComparison.OrdinalIgnoreCase))
            { return Path.Combine(normalized, "Contents", "MacOS", "Unity"); }
            if (WorkspaceFileProvider.PathComparer.Equals(fileName, "Unity") && File.Exists(normalized))
            { return normalized; }

            // macOS bundle nested under version root (e.g. /Applications/Unity/Hub/Editor/2022.3.17f1)
            string macBundle = Path.Combine(normalized, "Unity.app", "Contents", "MacOS", "Unity");
            if (Directory.Exists(Path.Combine(normalized, "Unity.app")) || File.Exists(macBundle))
            { return macBundle; }

            // Direct or Editor-nested Unity executable (Windows .exe or Linux binary)
            string directExe = Path.Combine(normalized, "Unity.exe");
            if (File.Exists(directExe)) { return directExe; }
            string nestedExe = Path.Combine(normalized, "Editor", "Unity.exe");
            if (File.Exists(nestedExe)) { return nestedExe; }

            string directUnix = Path.Combine(normalized, "Unity");
            if (File.Exists(directUnix)) { return directUnix; }
            string nestedUnix = Path.Combine(normalized, "Editor", "Unity");
            if (File.Exists(nestedUnix)) { return nestedUnix; }

            if (OperatingSystem.IsMacOS()) { return macBundle; }
            if (OperatingSystem.IsLinux()) { return nestedUnix; }
            return nestedExe;
        }

        public static string ResolveIncludeDirectory(string executable)
        {
            string dir = Path.GetDirectoryName(executable) ?? "";
            // macOS: .../Unity.app/Contents/MacOS/Unity -> .../Unity.app/Contents/CGIncludes
            if (Path.GetFileName(dir).Equals("MacOS", StringComparison.OrdinalIgnoreCase))
            {
                string? contents = Path.GetDirectoryName(dir);
                if (!string.IsNullOrEmpty(contents) && Path.GetFileName(contents).Equals("Contents", StringComparison.OrdinalIgnoreCase))
                {
                    string macIncludes = Path.Combine(contents, "CGIncludes");
                    if (Directory.Exists(macIncludes)) { return macIncludes; }
                    string macDataIncludes = Path.Combine(contents, "Resources", "CGIncludes");
                    if (Directory.Exists(macDataIncludes)) { return macDataIncludes; }
                    return macIncludes;
                }
            }
            return Path.Combine(dir, "Data", "CGIncludes");
        }

        public static IReadOnlyList<string> DefaultHubEditorRoots()
        {
            var roots = new List<string>();
            if (OperatingSystem.IsWindows())
            {
                string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                if (!string.IsNullOrEmpty(programFiles)) { roots.Add(Path.Combine(programFiles, "Unity", "Hub", "Editor")); }
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrEmpty(localAppData)) { roots.Add(Path.Combine(localAppData, "Unity", "Hub", "Editor")); }
            }
            else if (OperatingSystem.IsMacOS())
            {
                roots.Add("/Applications/Unity/Hub/Editor");
            }
            else if (OperatingSystem.IsLinux())
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(home)) { roots.Add(Path.Combine(home, "Unity", "Hub", "Editor")); }
                roots.Add("/opt/Unity/Hub/Editor");
            }
            return roots;
        }

        public static IReadOnlyList<string> ProbeHubEditorPaths(string version, IEnumerable<string>? hubRoots = null)
        {
            if (string.IsNullOrEmpty(version) || ParseVersion(version) != version) { return Array.Empty<string>(); }
            var candidates = new List<string>();
            var seen = new HashSet<string>(WorkspaceFileProvider.PathComparer);
            foreach (string hubRoot in hubRoots ?? DefaultHubEditorRoots())
            {
                if (string.IsNullOrWhiteSpace(hubRoot)) { continue; }
                string candidate = Path.Combine(hubRoot, version);
                if (Directory.Exists(candidate) && seen.Add(candidate)) { candidates.Add(candidate); }
            }
            return candidates;
        }

        public static string ReadBounded(string path, int maximumBytes = 16384)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > maximumBytes) { throw new IOException("Environment metadata exceeds " + maximumBytes + " bytes."); }
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        internal static string? ParseMacInfoPlistVersion(string plistXml)
        {
            if (string.IsNullOrEmpty(plistXml) || plistXml.Length > 65536) { return null; }
            string? ExtractKey(string key)
            {
                Match m = Regex.Match(plistXml,
                    @"<key>\s*" + Regex.Escape(key) + @"\s*</key>\s*<string>\s*(?<val>[^<]{1,160})\s*</string>",
                    RegexOptions.CultureInvariant);
                return m.Success ? m.Groups["val"].Value.Trim() : null;
            }
            string? buildNumber = ExtractKey("UnityBuildNumber");
            if (buildNumber != null && ParseMetadata(buildNumber) != null) { return buildNumber; }
            string? bundleVersion = ExtractKey("CFBundleVersion");
            if (bundleVersion != null && ParseMetadata(bundleVersion) != null) { return bundleVersion; }
            string? shortVersion = ExtractKey("CFBundleShortVersionString");
            if (shortVersion != null && ParseMetadata(shortVersion) != null) { return shortVersion; }
            return null;
        }

        internal static string? ParseLinuxVersionMetadata(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length > 16384) { return null; }
            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0) { continue; }
                if (ParseMetadata(line) != null) { return line; }
                int colon = line.IndexOf(':');
                if (colon > 0 && colon + 1 < line.Length)
                {
                    string candidate = line.Substring(colon + 1).Trim().Trim('"', ',', ' ');
                    if (ParseMetadata(candidate) != null) { return candidate; }
                }
            }
            return null;
        }

        public static UnityEnvironmentResult Discover(string root, IReadOnlyList<string> editorPaths, CancellationToken token = default)
            => Discover(root, editorPaths, ReadEditorProductVersion, token);

        public static UnityEnvironmentResult DiscoverWithHubFallback(string root, IReadOnlyList<string> editorPaths, IEnumerable<string>? hubRoots = null, CancellationToken token = default)
        {
            if (editorPaths.Count > 0) { return Discover(root, editorPaths, token); }
            UnityEnvironmentResult initial = Discover(root, Array.Empty<string>(), token);
            if (initial.Version == null) { return initial; }
            if (hubRoots != null)
            {
                var explicitHubCandidates = ProbeHubEditorPaths(initial.Version, hubRoots);
                return explicitHubCandidates.Count == 0 ? initial : Discover(root, explicitHubCandidates, token);
            }
            var candidates = new List<string>();
            var seen = new HashSet<string>(WorkspaceFileProvider.PathComparer);
            void AddCandidate(string candidate)
            {
                if (candidates.Count >= 32 || string.IsNullOrWhiteSpace(candidate) || !Path.IsPathFullyQualified(candidate)) { return; }
                string normalized = WorkspaceFileProvider.Normalize(candidate);
                if (seen.Add(normalized)) { candidates.Add(normalized); }
            }
            foreach (string envPath in ParseEnvironmentEditorPaths(Environment.GetEnvironmentVariable("UNITY_EDITOR_PATH")))
            {
                AddCandidate(envPath);
            }
            foreach (string hubCandidate in ProbeHubEditorPaths(initial.Version, DefaultHubEditorRootsWithConfig()))
            {
                AddCandidate(hubCandidate);
            }
            foreach (string hubJsonCandidate in ProbeHubEditorsJsonPaths(initial.Version))
            {
                AddCandidate(hubJsonCandidate);
            }
            return candidates.Count == 0 ? initial : Discover(root, candidates, token);
        }

        internal static IReadOnlyList<string> ParseEnvironmentEditorPaths(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) { return Array.Empty<string>(); }
            var results = new List<string>();
            foreach (string raw in value.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = raw.Trim().Trim('"');
                if (trimmed.Length == 0 || !Path.IsPathFullyQualified(trimmed)) { continue; }
                results.Add(WorkspaceFileProvider.Normalize(trimmed));
                if (results.Count >= 8) { break; }
            }
            return results;
        }

        internal static string? ParseHubSecondaryInstallRoot(string json)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > 16384) { return null; }
            try
            {
                using JsonDocument doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.String)
                {
                    string? path = doc.RootElement.GetString()?.Trim();
                    return !string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path) ? WorkspaceFileProvider.Normalize(path) : null;
                }
            }
            catch (JsonException) { }
            return null;
        }

        internal static IReadOnlyList<string> ParseHubEditorsJson(string json, string version)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > 131072 || string.IsNullOrEmpty(version) || ParseVersion(version) != version)
            { return Array.Empty<string>(); }
            var results = new List<string>();
            try
            {
                using JsonDocument doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) { return results; }
                foreach (JsonProperty entry in doc.RootElement.EnumerateObject())
                {
                    string? entryVersion = ParseVersion(entry.Name);
                    if (entryVersion == null && entry.Value.ValueKind == JsonValueKind.Object &&
                        entry.Value.TryGetProperty("version", out JsonElement verProp) && verProp.ValueKind == JsonValueKind.String)
                    {
                        entryVersion = ParseVersion(verProp.GetString() ?? "");
                    }
                    if (!string.Equals(entryVersion, version, StringComparison.Ordinal)) { continue; }
                    if (entry.Value.ValueKind != JsonValueKind.Object || !entry.Value.TryGetProperty("location", out JsonElement locProp)) { continue; }
                    if (locProp.ValueKind == JsonValueKind.String)
                    {
                        string? p = locProp.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(p) && Path.IsPathFullyQualified(p)) { results.Add(WorkspaceFileProvider.Normalize(p)); }
                    }
                    else if (locProp.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement item in locProp.EnumerateArray())
                        {
                            if (item.ValueKind != JsonValueKind.String) { continue; }
                            string? p = item.GetString()?.Trim();
                            if (!string.IsNullOrEmpty(p) && Path.IsPathFullyQualified(p)) { results.Add(WorkspaceFileProvider.Normalize(p)); }
                            if (results.Count >= 16) { break; }
                        }
                    }
                    if (results.Count >= 16) { break; }
                }
            }
            catch (JsonException) { }
            return results;
        }

        private static string? HubConfigDirectory()
        {
            if (OperatingSystem.IsWindows())
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return string.IsNullOrEmpty(appData) ? null : Path.Combine(appData, "UnityHub");
            }
            if (OperatingSystem.IsMacOS())
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return string.IsNullOrEmpty(home) ? null : Path.Combine(home, "Library", "Application Support", "UnityHub");
            }
            if (OperatingSystem.IsLinux())
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                return string.IsNullOrEmpty(home) ? null : Path.Combine(home, ".config", "UnityHub");
            }
            return null;
        }

        private static IReadOnlyList<string> DefaultHubEditorRootsWithConfig()
        {
            var roots = new List<string>(DefaultHubEditorRoots());
            string? hubConfig = HubConfigDirectory();
            if (!string.IsNullOrEmpty(hubConfig))
            {
                string secondaryFile = Path.Combine(hubConfig, "secondaryInstallPath.json");
                try
                {
                    if (File.Exists(secondaryFile))
                    {
                        string? customRoot = ParseHubSecondaryInstallRoot(ReadBounded(secondaryFile, 16384));
                        if (!string.IsNullOrEmpty(customRoot)) { roots.Add(customRoot); }
                    }
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { }
            }
            return roots;
        }

        private static IReadOnlyList<string> ProbeHubEditorsJsonPaths(string version)
        {
            string? hubConfig = HubConfigDirectory();
            if (string.IsNullOrEmpty(hubConfig)) { return Array.Empty<string>(); }
            string editorsFile = Path.Combine(hubConfig, "editors.json");
            try
            {
                if (File.Exists(editorsFile))
                {
                    return ParseHubEditorsJson(ReadBounded(editorsFile, 131072), version);
                }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { }
            return Array.Empty<string>();
        }

        private static string? ReadEditorProductVersion(string executable)
        {
            string dir = Path.GetDirectoryName(executable) ?? "";
            // macOS bundle Info.plist (works on macOS and in cross-platform fixture tests)
            if (Path.GetFileName(dir).Equals("MacOS", StringComparison.OrdinalIgnoreCase))
            {
                string? contents = Path.GetDirectoryName(dir);
                if (!string.IsNullOrEmpty(contents))
                {
                    string plist = Path.Combine(contents, "Info.plist");
                    if (File.Exists(plist)) { return ParseMacInfoPlistVersion(ReadBounded(plist, 65536)); }
                }
            }
            // Windows PE ProductVersion
            if (OperatingSystem.IsWindows() && executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return FileVersionInfo.GetVersionInfo(executable).ProductVersion;
            }
            // Linux / non-PE metadata files adjacent to the Unity binary (never infer from folder name)
            foreach (string candidate in new[]
            {
                Path.Combine(dir, "Data", "Version.txt"),
                Path.Combine(dir, "Data", "UnityVersion.txt"),
                Path.Combine(dir, "Data", "BuildInfo.txt")
            })
            {
                if (File.Exists(candidate))
                {
                    string? parsed = ParseLinuxVersionMetadata(ReadBounded(candidate));
                    if (parsed != null) { return parsed; }
                }
            }
            return null;
        }

        // Tests inject only the metadata read, never production installation metadata.
        internal static UnityEnvironmentResult Discover(string root, IReadOnlyList<string> editorPaths,
            Func<string, string?> readProductVersion, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            string? version = null;
            string? revisionVersion = null;
            var reasons = new List<string>();
            try
            {
                if (!IsProject(root)) { return new UnityEnvironmentResult(root, null, null, null, new[] { "Invalid Unity project markers." }); }
                foreach (string line in ReadBounded(Path.Combine(root, "ProjectSettings", "ProjectVersion.txt")).Split('\n'))
                {
                    if (line.StartsWith("m_EditorVersion:", StringComparison.Ordinal)) { version = ParseVersion(line.Substring(16).Trim()); }
                    if (line.StartsWith("m_EditorVersionWithRevision:", StringComparison.Ordinal)) { revisionVersion = line.Substring(28).Trim(); }
                }
                if (version == null) { return new UnityEnvironmentResult(root, null, null, null, new[] { "Missing or invalid m_EditorVersion." }); }
                if (revisionVersion != null && ParseVersion(revisionVersion) != version)
                { return new UnityEnvironmentResult(root, version, null, null, new[] { "Invalid or inconsistent m_EditorVersionWithRevision." }); }
                var matches = new List<(string editor, string includes)>();
                var seen = new HashSet<string>(WorkspaceFileProvider.PathComparer);
                foreach (string editor in editorPaths.Take(32))
                {
                    token.ThrowIfCancellationRequested();
                    string executable = NormalizeEditorExecutable(editor);
                    if (!seen.Add(executable)) { continue; }
                    string includes = ResolveIncludeDirectory(executable);
                    try
                    {
                        if (!File.Exists(executable)) { reasons.Add(editor + ": Unity editor executable is missing."); continue; }
                        string? product = readProductVersion(executable);
                        token.ThrowIfCancellationRequested();
                        var metadata = product == null ? null : ParseMetadata(product);
                        if (metadata == null) { reasons.Add(editor + ": unsupported platform or invalid ProductVersion metadata."); continue; }
                        if (metadata.Value.version != version) { reasons.Add(editor + ": exact editor version mismatch."); continue; }
                        string? projectRevision = revisionVersion == null ? null : ParseMetadata(revisionVersion)?.revision;
                        if (projectRevision != null && metadata.Value.revision != null &&
                            !string.Equals(projectRevision, metadata.Value.revision, StringComparison.OrdinalIgnoreCase))
                        { reasons.Add(editor + ": revision mismatch."); continue; }
                        if (!Directory.Exists(includes)) { reasons.Add(editor + ": CGIncludes is missing."); continue; }
                        matches.Add((executable, includes));
                    }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is System.ComponentModel.Win32Exception)
                    { reasons.Add(editor + ": metadata could not be read."); }
                }
                if (matches.Count == 1) { return new UnityEnvironmentResult(root, version, matches[0].editor, matches[0].includes, reasons); }
                reasons.Add(matches.Count > 1 ? "Ambiguous exact editor matches; configure one editorPaths entry or explicit includes." : "No verified exact editor installation found.");
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            { reasons.Add("Project version metadata could not be read."); }
            return new UnityEnvironmentResult(root, version, null, null, reasons);
        }
    }

    public sealed class UnityEnvironmentResult
    {
        public UnityEnvironmentResult(string root, string? version, string? editor, string? includes, IEnumerable<string> reasons)
        { ProjectRoot = root; Version = version; EditorPath = editor; UnityIncludeDirectory = includes; Reasons = reasons.ToArray(); }
        public string ProjectRoot { get; }
        public string? Version { get; }
        // Canonical editor executable path, independent of whether configuration supplied a root, bundle or executable.
        public string? EditorPath { get; }
        public string? UnityIncludeDirectory { get; }
        public IReadOnlyList<string> Reasons { get; }
    }
}
