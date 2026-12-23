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
            string legacyIncludes = Path.Combine(dir, "Data", "CGIncludes");
            if (Directory.Exists(legacyIncludes)) { return legacyIncludes; }
            // Unity 6+ moved built-in CGIncludes under Editor/Data/Resources/CGIncludes.
            string unity6Includes = Path.Combine(dir, "Data", "Resources", "CGIncludes");
            if (Directory.Exists(unity6Includes)) { return unity6Includes; }
            return legacyIncludes;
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

        private const int MaxHubEditorsJsonLength = 131072;
        private const int MaxHubEditorLocations = 16;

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

        /// <summary>
        /// Reads editor locations from Unity Hub's editors.json (object keyed by version) or
        /// editors-v2.json ({ "data": [ ... ] }). Recorded versions only order the result, because
        /// Hub keeps them after an editor is replaced in place; callers verify the executable itself.
        /// </summary>
        internal static IReadOnlyList<string> ParseHubEditorsJson(string json, string version)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > MaxHubEditorsJsonLength || string.IsNullOrEmpty(version) || ParseVersion(version) != version)
            { return Array.Empty<string>(); }
            var matching = new List<string>();
            var others = new List<string>();
            try
            {
                using JsonDocument doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) { return Array.Empty<string>(); }
                if (doc.RootElement.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement entry in data.EnumerateArray()) { AddEntry(null, entry); }
                }
                else
                {
                    foreach (JsonProperty entry in doc.RootElement.EnumerateObject()) { AddEntry(entry.Name, entry.Value); }
                }
            }
            catch (JsonException) { return Array.Empty<string>(); }
            return matching.Concat(others).Distinct(WorkspaceFileProvider.PathComparer).Take(MaxHubEditorLocations).ToArray();

            void AddEntry(string? key, JsonElement entry)
            {
                if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("location", out JsonElement location)) { return; }
                string? recorded = key == null ? null : ParseVersion(key);
                if (recorded == null && entry.TryGetProperty("version", out JsonElement property) && property.ValueKind == JsonValueKind.String)
                {
                    recorded = ParseVersion(property.GetString() ?? "");
                }
                List<string> target = string.Equals(recorded, version, StringComparison.Ordinal) ? matching : others;
                if (location.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement item in location.EnumerateArray()) { AddLocation(item, target); }
                }
                else { AddLocation(location, target); }
            }

            static void AddLocation(JsonElement location, List<string> target)
            {
                if (target.Count >= MaxHubEditorLocations || location.ValueKind != JsonValueKind.String) { return; }
                string? path = location.GetString()?.Trim();
                if (!string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path)) { target.Add(WorkspaceFileProvider.Normalize(path)); }
            }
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
            return string.IsNullOrEmpty(hubConfig) ? Array.Empty<string>() : ProbeHubEditorsJsonPaths(hubConfig, version);
        }

        internal static IReadOnlyList<string> ProbeHubEditorsJsonPaths(string hubConfig, string version)
        {
            var results = new List<string>();
            // Current Hub releases maintain editors-v2.json and may leave editors.json stale; older ones only write editors.json.
            foreach (string name in new[] { "editors-v2.json", "editors.json" })
            {
                string editorsFile = Path.Combine(hubConfig, name);
                try
                {
                    if (File.Exists(editorsFile)) { results.AddRange(ParseHubEditorsJson(ReadBounded(editorsFile, MaxHubEditorsJsonLength), version)); }
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { }
            }
            return results.Distinct(WorkspaceFileProvider.PathComparer).ToArray();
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

        private static readonly object ProcessProbeLock = new object();
        private static long lastProcessProbeTicks;
        private static IReadOnlyList<string> cachedProcessPaths = Array.Empty<string>();
        private static readonly long ProcessProbeTtlTicks = TimeSpan.FromSeconds(30).Ticks;

        internal readonly struct ParsedUnityVersion
        {
            public ParsedUnityVersion(int major, int minor, int patch, char releaseKind, int releaseNumber, string vendor, string fullVersion, string? revision)
            {
                Major = major;
                Minor = minor;
                Patch = patch;
                ReleaseKind = releaseKind;
                ReleaseNumber = releaseNumber;
                Vendor = vendor;
                FullVersion = fullVersion;
                Revision = revision;
            }
            public int Major { get; }
            public int Minor { get; }
            public int Patch { get; }
            public char ReleaseKind { get; }
            public int ReleaseNumber { get; }
            public string Vendor { get; }
            public string FullVersion { get; }
            public string? Revision { get; }
        }

        internal static ParsedUnityVersion? ParseDetailedVersion(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 160) { return null; }
            Match match = Regex.Match(value,
                @"\A(?<version>(?<major>[0-9]{1,4})\.(?<minor>[0-9]{1,3})\.(?<patch>[0-9]{1,4})(?<kind>[abfp])(?<rel>[0-9]{1,4})(?<vendor>[A-Za-z][A-Za-z0-9.\-]{0,95})?)(?: \((?<revision>[0-9a-fA-F]{1,40})\)|_(?<revision>[0-9a-fA-F]{1,40}))?\z",
                RegexOptions.CultureInvariant);
            if (!match.Success) { return null; }
            if (!int.TryParse(match.Groups["major"].Value, out int major) ||
                !int.TryParse(match.Groups["minor"].Value, out int minor) ||
                !int.TryParse(match.Groups["patch"].Value, out int patch) ||
                !int.TryParse(match.Groups["rel"].Value, out int rel))
            { return null; }
            string vendor = match.Groups["vendor"].Success ? match.Groups["vendor"].Value : "";
            string? revision = match.Groups["revision"].Success ? match.Groups["revision"].Value : null;
            return new ParsedUnityVersion(major, minor, patch, match.Groups["kind"].Value[0], rel, vendor, match.Groups["version"].Value, revision);
        }

        private static bool HasDirectEditorExecutable(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) { return false; }
            string fileName = Path.GetFileName(directory);
            if (WorkspaceFileProvider.PathComparer.Equals(fileName, "Unity.exe") ||
                fileName.Equals("Unity.app", StringComparison.OrdinalIgnoreCase) ||
                (WorkspaceFileProvider.PathComparer.Equals(fileName, "Unity") && File.Exists(directory)))
            { return true; }
            return File.Exists(Path.Combine(directory, "Unity.exe")) ||
                File.Exists(Path.Combine(directory, "Editor", "Unity.exe")) ||
                File.Exists(Path.Combine(directory, "Unity.app", "Contents", "MacOS", "Unity")) ||
                File.Exists(Path.Combine(directory, "Unity")) ||
                File.Exists(Path.Combine(directory, "Editor", "Unity"));
        }

        internal static IReadOnlyList<string> ExpandEditorPath(string path, int maxChildren = 32)
        {
            if (string.IsNullOrWhiteSpace(path)) { return Array.Empty<string>(); }
            string normalized = WorkspaceFileProvider.Normalize(path);
            if (HasDirectEditorExecutable(normalized) || !Directory.Exists(normalized))
            {
                return new[] { normalized };
            }
            var expanded = new List<string>();
            try
            {
                var subdirs = Directory.GetDirectories(normalized);
                Array.Sort(subdirs, WorkspaceFileProvider.PathComparer);
                int inspected = 0;
                foreach (string child in subdirs)
                {
                    if (++inspected > 64 || expanded.Count >= maxChildren) { break; }
                    if (HasDirectEditorExecutable(child))
                    {
                        expanded.Add(WorkspaceFileProvider.Normalize(child));
                    }
                }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { }
            return expanded.Count > 0 ? expanded : new[] { normalized };
        }

        internal static IReadOnlyList<string> ParseEditorInstanceJson(string json, Func<int, string?>? resolveProcessById = null)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > 16384) { return Array.Empty<string>(); }
            var results = new List<string>();
            var seen = new HashSet<string>(WorkspaceFileProvider.PathComparer);
            void AddPath(string? candidate)
            {
                if (string.IsNullOrWhiteSpace(candidate)) { return; }
                string trimmed = candidate.Trim();
                if (!Path.IsPathFullyQualified(trimmed)) { return; }
                string normalized = WorkspaceFileProvider.Normalize(trimmed);
                if (seen.Add(normalized)) { results.Add(normalized); }
            }
            try
            {
                using JsonDocument doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) { return results; }
                if (doc.RootElement.TryGetProperty("app_path", out JsonElement appPath) && appPath.ValueKind == JsonValueKind.String)
                {
                    AddPath(appPath.GetString());
                }
                if (doc.RootElement.TryGetProperty("app_contents_path", out JsonElement contentsPath) && contentsPath.ValueKind == JsonValueKind.String)
                {
                    string? rawContents = contentsPath.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(rawContents) && Path.IsPathFullyQualified(rawContents))
                    {
                        string normalizedContents = WorkspaceFileProvider.Normalize(rawContents);
                        string? parent = Path.GetDirectoryName(normalizedContents);
                        if (!string.IsNullOrEmpty(parent)) { AddPath(parent); }
                    }
                }
                if (doc.RootElement.TryGetProperty("process_id", out JsonElement pidProp) && pidProp.ValueKind == JsonValueKind.Number && pidProp.TryGetInt32(out int pid) && pid > 0)
                {
                    var resolver = resolveProcessById ?? TryGetProcessExecutable;
                    AddPath(resolver(pid));
                }
            }
            catch (JsonException) { }
            return results;
        }

        private static string? TryGetProcessExecutable(int pid)
        {
            try
            {
                using Process process = Process.GetProcessById(pid);
                return process.MainModule?.FileName;
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException || error is System.ComponentModel.Win32Exception || error is NotSupportedException || error is PlatformNotSupportedException)
            {
                return null;
            }
        }

        private static IReadOnlyList<string> ProbeRunningUnityProcessesCached()
        {
            long now = DateTime.UtcNow.Ticks;
            lock (ProcessProbeLock)
            {
                if (now - lastProcessProbeTicks < ProcessProbeTtlTicks)
                {
                    return cachedProcessPaths;
                }
            }
            var found = new List<string>();
            var seen = new HashSet<string>(WorkspaceFileProvider.PathComparer);
            try
            {
                Process[] processes = Process.GetProcessesByName("Unity");
                int count = 0;
                foreach (Process process in processes)
                {
                    using (process)
                    {
                        if (++count > 16) { continue; }
                        try
                        {
                            string? path = process.MainModule?.FileName;
                            if (!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
                            {
                                string normalized = WorkspaceFileProvider.Normalize(path);
                                if (seen.Add(normalized)) { found.Add(normalized); }
                            }
                        }
                        catch (Exception error) when (error is InvalidOperationException || error is System.ComponentModel.Win32Exception || error is NotSupportedException || error is PlatformNotSupportedException)
                        { }
                    }
                }
            }
            catch (Exception error) when (error is InvalidOperationException || error is System.ComponentModel.Win32Exception || error is NotSupportedException || error is PlatformNotSupportedException)
            { }
            lock (ProcessProbeLock)
            {
                cachedProcessPaths = found;
                lastProcessProbeTicks = now;
            }
            return found;
        }

        private static IReadOnlyList<string> ProbeEditorInstanceFile(string projectRoot, Func<int, string?>? resolveProcessById = null)
        {
            string instancePath = Path.Combine(projectRoot, "Library", "EditorInstance.json");
            try
            {
                if (!File.Exists(instancePath)) { return Array.Empty<string>(); }
                return ParseEditorInstanceJson(ReadBounded(instancePath, 16384), resolveProcessById);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                return Array.Empty<string>();
            }
        }

        public static UnityEnvironmentResult DiscoverBest(
            string root,
            IReadOnlyList<string> editorPaths,
            bool allowCompatible = true,
            bool enableAutoDiscovery = true,
            CancellationToken token = default)
            => DiscoverBest(root, editorPaths, allowCompatible, enableAutoDiscovery, ReadEditorProductVersion, null, null, null, token);

        internal static UnityEnvironmentResult DiscoverBest(
            string root,
            IReadOnlyList<string> editorPaths,
            bool allowCompatible,
            bool enableAutoDiscovery,
            Func<string, string?> readProductVersion,
            Func<IReadOnlyList<string>>? probeRunningProcesses = null,
            Func<int, string?>? resolveProcessById = null,
            IEnumerable<string>? hubRoots = null,
            CancellationToken token = default)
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
                ParsedUnityVersion? targetParsed = ParseDetailedVersion(revisionVersion ?? version);
                if (targetParsed == null) { return new UnityEnvironmentResult(root, version, null, null, new[] { "Missing or invalid m_EditorVersion." }); }
                ParsedUnityVersion target = targetParsed.Value;

                // Evaluate candidates incrementally so exact hits from fast sources (editorPaths / EditorInstance.json)
                // avoid unnecessary OS process enumeration and Hub scans.
                var seen = new HashSet<string>(WorkspaceFileProvider.PathComparer);
                int evaluatedCount = 0;
                (int Tier, int VendorMismatch, int PatchDistance, int PreferNewer, int SourceRank, string Executable, string Includes, string Quality, string Source, string MatchedVersion)? best = null;

                void EvaluateCandidate(string rawPath, string source, int sourceRank)
                {
                    if (evaluatedCount >= 64 || string.IsNullOrWhiteSpace(rawPath) || !Path.IsPathFullyQualified(rawPath)) { return; }
                    token.ThrowIfCancellationRequested();
                    string executable = NormalizeEditorExecutable(rawPath);
                    if (!seen.Add(executable)) { return; }
                    evaluatedCount++;
                    string includes = ResolveIncludeDirectory(executable);
                    try
                    {
                        if (!File.Exists(executable)) { reasons.Add(rawPath + ": Unity editor executable is missing."); return; }
                        string? product = readProductVersion(executable);
                        token.ThrowIfCancellationRequested();
                        ParsedUnityVersion? foundParsed = product == null ? null : ParseDetailedVersion(product);
                        if (foundParsed == null) { reasons.Add(rawPath + ": unsupported platform or invalid ProductVersion metadata."); return; }
                        if (!Directory.Exists(includes)) { reasons.Add(rawPath + ": CGIncludes is missing."); return; }
                        ParsedUnityVersion found = foundParsed.Value;

                        int tier;
                        string quality;
                        int vendorMismatch = 0;
                        int patchDistance = 0;
                        int preferNewer = 0;

                        bool sameVersion = string.Equals(found.FullVersion, target.FullVersion, StringComparison.Ordinal);
                        bool revisionConflict = target.Revision != null && found.Revision != null &&
                            !string.Equals(target.Revision, found.Revision, StringComparison.OrdinalIgnoreCase);

                        if (sameVersion && !revisionConflict)
                        {
                            tier = 1;
                            quality = "exact";
                        }
                        else if (allowCompatible && sameVersion)
                        {
                            tier = 2;
                            quality = "versionExact";
                        }
                        else if (allowCompatible && found.Major == target.Major && found.Minor == target.Minor)
                        {
                            tier = 3;
                            quality = "minorCompatible";
                            vendorMismatch = string.Equals(found.Vendor, target.Vendor, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
                            patchDistance = Math.Abs(found.Patch - target.Patch);
                            preferNewer = found.Patch >= target.Patch ? 0 : 1;
                        }
                        else
                        {
                            reasons.Add(rawPath + ": editor version mismatch (" + found.FullVersion + ").");
                            return;
                        }

                        var score = (tier, vendorMismatch, patchDistance, preferNewer, sourceRank, executable, includes, quality, source, found.FullVersion);
                        if (best == null || CompareScore(score, best.Value) < 0)
                        {
                            best = score;
                        }
                    }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is System.ComponentModel.Win32Exception)
                    { reasons.Add(rawPath + ": metadata could not be read."); }
                }

                // 0. Explicit editorPaths (highest priority; supports 1-level parent folder expansion)
                foreach (string configured in editorPaths.Take(32))
                {
                    token.ThrowIfCancellationRequested();
                    foreach (string expanded in ExpandEditorPath(configured, 32))
                    {
                        EvaluateCandidate(expanded, "editorPaths", 0);
                    }
                }

                if (enableAutoDiscovery && (best == null || best.Value.Tier > 1))
                {
                    // 1. Project Library/EditorInstance.json (active editor for this exact project)
                    foreach (string path in ProbeEditorInstanceFile(root, resolveProcessById))
                    {
                        EvaluateCandidate(path, "editorInstance", 1);
                    }
                    // Short-circuit before OS process enumeration or Hub scans if an exact match is already found.
                    if (best == null || best.Value.Tier > 1)
                    {
                        // 2. Running Unity processes (cached with short TTL in production)
                        IReadOnlyList<string> running = probeRunningProcesses != null ? probeRunningProcesses() : ProbeRunningUnityProcessesCached();
                        foreach (string path in running)
                        {
                            EvaluateCandidate(path, "runningProcess", 2);
                        }
                    }
                    if (best == null || best.Value.Tier > 1)
                    {
                        if (hubRoots != null)
                        {
                            // Isolated test/custom hub roots only
                            foreach (string hubRoot in hubRoots)
                            {
                                foreach (string expanded in ExpandEditorPath(hubRoot, 32))
                                {
                                    EvaluateCandidate(expanded, "unityHub", 4);
                                }
                            }
                        }
                        else
                        {
                            // 3. Environment variable UNITY_EDITOR_PATH
                            foreach (string envPath in ParseEnvironmentEditorPaths(Environment.GetEnvironmentVariable("UNITY_EDITOR_PATH")))
                            {
                                foreach (string expanded in ExpandEditorPath(envPath, 16))
                                {
                                    EvaluateCandidate(expanded, "environment", 3);
                                }
                            }
                            if (best == null || best.Value.Tier > 1)
                            {
                                // 4. Unity Hub default & configured roots + editors.json
                                foreach (string hubRoot in DefaultHubEditorRootsWithConfig())
                                {
                                    if (!Directory.Exists(hubRoot)) { continue; }
                                    foreach (string expanded in ExpandEditorPath(hubRoot, 32))
                                    {
                                        EvaluateCandidate(expanded, "unityHub", 4);
                                    }
                                }
                                foreach (string hubJsonPath in ProbeHubEditorsJsonPaths(version))
                                {
                                    EvaluateCandidate(hubJsonPath, "unityHub", 4);
                                }
                            }
                        }
                    }
                }

                if (best != null)
                {
                    var selected = best.Value;
                    var finalReasons = new List<string>();
                    if (selected.Quality == "versionExact")
                    {
                        finalReasons.Add("Matched Unity " + selected.MatchedVersion + " with different revision (" + selected.Source + ").");
                    }
                    else if (selected.Quality == "minorCompatible")
                    {
                        finalReasons.Add("Using compatible Unity " + selected.MatchedVersion + " for project " + target.FullVersion + " (" + selected.Source + ").");
                    }
                    return new UnityEnvironmentResult(root, version, selected.Executable, selected.Includes, finalReasons, selected.Quality, selected.Source, selected.MatchedVersion);
                }

                reasons.Add(allowCompatible
                    ? "No verified exact or minor-compatible editor installation found."
                    : "No verified exact editor installation found.");
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            { reasons.Add("Project version metadata could not be read."); }
            return new UnityEnvironmentResult(root, version, null, null, reasons, "none", "none", null);
        }

        private static int CompareScore(
            (int Tier, int VendorMismatch, int PatchDistance, int PreferNewer, int SourceRank, string Executable, string Includes, string Quality, string Source, string MatchedVersion) a,
            (int Tier, int VendorMismatch, int PatchDistance, int PreferNewer, int SourceRank, string Executable, string Includes, string Quality, string Source, string MatchedVersion) b)
        {
            int c = a.Tier.CompareTo(b.Tier); if (c != 0) return c;
            c = a.VendorMismatch.CompareTo(b.VendorMismatch); if (c != 0) return c;
            c = a.PatchDistance.CompareTo(b.PatchDistance); if (c != 0) return c;
            c = a.PreferNewer.CompareTo(b.PreferNewer); if (c != 0) return c;
            c = a.SourceRank.CompareTo(b.SourceRank); if (c != 0) return c;
            return WorkspaceFileProvider.PathComparer.Compare(a.Executable, b.Executable);
        }
    }

    public sealed class UnityEnvironmentResult
    {
        public UnityEnvironmentResult(string root, string? version, string? editor, string? includes, IEnumerable<string> reasons,
            string matchQuality = "none", string selectedSource = "none", string? matchedVersion = null)
        {
            ProjectRoot = root;
            Version = version;
            EditorPath = editor;
            UnityIncludeDirectory = includes;
            Reasons = reasons.ToArray();
            MatchQuality = editor == null ? "none" : (matchQuality == "none" ? "exact" : matchQuality);
            SelectedSource = editor == null ? "none" : selectedSource;
            MatchedVersion = editor == null ? null : (matchedVersion ?? version);
        }
        public string ProjectRoot { get; }
        public string? Version { get; }
        // Canonical editor executable path, independent of whether configuration supplied a root, bundle or executable.
        public string? EditorPath { get; }
        public string? UnityIncludeDirectory { get; }
        public IReadOnlyList<string> Reasons { get; }
        public string MatchQuality { get; }
        public string SelectedSource { get; }
        public string? MatchedVersion { get; }
    }
}
