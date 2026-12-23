using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace ShaderLab.Workspaces
{
    public sealed class IncludeConfiguration
    {
        public IncludeConfiguration(string projectRoot, IEnumerable<string>? searchDirectories = null, string? unityIncludeDirectory = null, bool undefinedMacrosAreZero = false, AnalysisProfile? analysisProfile = null, EditorAnalysisVariant? analysisVariant = null, ShaderLab.Preprocessing.DefineContinuationPolicy defineContinuationPolicy = ShaderLab.Preprocessing.DefineContinuationPolicy.Strict)
        {
            DefineContinuationPolicy = defineContinuationPolicy;
            Profile = analysisProfile ?? AnalysisProfile.Symbolic;
            Variant = analysisVariant ?? EditorAnalysisVariant.Symbolic;
            UndefinedMacrosAreZero = undefinedMacrosAreZero;
            ProjectRoot = Absolute(projectRoot);
            SearchDirectories = (searchDirectories ?? Array.Empty<string>()).Select(Absolute).Distinct(WorkspaceFileProvider.PathComparer).ToList().AsReadOnly();
            UnityIncludeDirectory = unityIncludeDirectory == null ? null : Absolute(unityIncludeDirectory);
        }
        public static bool TryParse(JsonElement settings, out IncludeConfiguration? configuration, out string? problem)
        {
            configuration = null; problem = null;
            try
            {
                string root = settings.GetProperty("projectRoot").GetString() ?? throw new ArgumentException("projectRoot is required.");
                List<string> directories = new List<string>();
                if (settings.TryGetProperty("includeDirectories", out JsonElement paths))
                { foreach (JsonElement path in paths.EnumerateArray()) { directories.Add(path.GetString() ?? throw new ArgumentException("Invalid include directory.")); } }
                string? unity = settings.TryGetProperty("unityIncludeDirectory", out JsonElement value) ? value.GetString() : null;
                bool closed = false;
                if (settings.TryGetProperty("undefinedMacrosAreZero", out JsonElement policy)) { closed = policy.GetBoolean(); }
                configuration = new IncludeConfiguration(root, directories, unity, closed);
                return true;
            }
            catch (Exception error) when (error is ArgumentException || error is InvalidOperationException || error is KeyNotFoundException)
            { problem = "Invalid include configuration: " + error.Message; return false; }
        }
        private static string Absolute(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) { throw new ArgumentException("Include configuration paths must be absolute."); }
            return WorkspaceFileProvider.Normalize(path);
        }
        public ShaderLab.Preprocessing.DefineContinuationPolicy DefineContinuationPolicy { get; }
        public EditorAnalysisVariant Variant { get; }
        public IncludeConfiguration WithVariant(EditorAnalysisVariant variant) => new IncludeConfiguration(ProjectRoot, SearchDirectories, UnityIncludeDirectory, UndefinedMacrosAreZero, Profile, variant, DefineContinuationPolicy);
        public AnalysisProfile Profile { get; }
        public IncludeConfiguration WithProfile(AnalysisProfile profile) => new IncludeConfiguration(ProjectRoot, SearchDirectories, UnityIncludeDirectory, UndefinedMacrosAreZero, profile, Variant, DefineContinuationPolicy);
        public bool UndefinedMacrosAreZero { get; }
        // Editor closes the initial environment; legacy true also closes symbolic mode.
        public bool EffectiveUndefinedMacrosAreZero => Variant.Mode == "editor" || UndefinedMacrosAreZero;
        public string ProjectRoot { get; }
        public IReadOnlyList<string> SearchDirectories { get; }
        public string? UnityIncludeDirectory { get; }
    }
    public enum IncludeFailureKind { None, Unavailable, ResourceLimit, Error }
    public sealed class IncludeResolution
    {
        internal IncludeResolution(WorkspaceFile? file, List<string> attempts, string? problem, IncludeFailureKind failureKind = IncludeFailureKind.Unavailable)
        { File = file; Attempts = attempts.AsReadOnly(); Problem = problem; FailureKind = file != null ? IncludeFailureKind.None : failureKind; }
        public IncludeFailureKind FailureKind { get; }
        public WorkspaceFile? File { get; }
        public IReadOnlyList<string> Attempts { get; }
        public string? Problem { get; }
    }
    public sealed class IncludeResolver
    {
        private readonly WorkspaceFileProvider files;
        public IncludeResolver(WorkspaceFileProvider files) { this.files = files ?? throw new ArgumentNullException(nameof(files)); }
        public IncludeResolution Resolve(string includingFile, string include, bool angled, IncludeConfiguration configuration, DependencySnapshot? dependencies = null, CancellationToken cancellation = default)
        {
            ArgumentNullException.ThrowIfNull(configuration);
            cancellation.ThrowIfCancellationRequested();
            WorkspaceFile? Read(string path) { return dependencies == null ? files.Read(path) : dependencies.Read(path, cancellation); }
            List<string> attempts = new List<string>();
            if (string.IsNullOrWhiteSpace(include) || Path.IsPathRooted(include) || include.Contains(':')) { return new IncludeResolution(null, attempts, "Include must be a relative source path.", IncludeFailureKind.Error); }
            string portable = include.Replace('\\', '/');
            List<string> candidates = new List<string>();
            try
            {
                if (portable.StartsWith("Packages/", StringComparison.Ordinal))
                {
                    string[] parts = portable.Split('/', 3);
                    if (parts.Length != 3 || parts[1] == ".." || parts[1] == ".") { return new IncludeResolution(null, attempts, "Invalid package path.", IncludeFailureKind.Error); }
                    string? package = FindPackage(configuration.ProjectRoot, configuration.UnityIncludeDirectory, parts[1], attempts, Read, dependencies, cancellation, out string? problem);
                    if (package == null) { return new IncludeResolution(null, attempts, problem); }
                    string target = Path.GetFullPath(Path.Combine(package, parts[2]));
                    if (!Inside(package, target)) { return new IncludeResolution(null, attempts, "Package include escapes its package root.", IncludeFailureKind.Error); }
                    candidates.Add(target);
                }
                else if (portable.StartsWith("Assets/", StringComparison.Ordinal))
                {
                    string target = Path.GetFullPath(Path.Combine(configuration.ProjectRoot, portable));
                    if (!Inside(Path.Combine(configuration.ProjectRoot, "Assets"), target)) { return new IncludeResolution(null, attempts, "Assets include escapes Assets.", IncludeFailureKind.Error); }
                    candidates.Add(target);
                }
                else
                {
                    if (!angled) { candidates.Add(Path.Combine(Path.GetDirectoryName(WorkspaceFileProvider.Normalize(includingFile))!, portable)); }
                    foreach (string directory in configuration.SearchDirectories) { candidates.Add(Path.Combine(directory, portable)); }
                    if (configuration.UnityIncludeDirectory != null) { candidates.Add(Path.Combine(configuration.UnityIncludeDirectory, portable)); }
                }
                foreach (string path in candidates.Select(WorkspaceFileProvider.Normalize).Distinct(WorkspaceFileProvider.PathComparer))
                {
                    attempts.Add(path);
                    cancellation.ThrowIfCancellationRequested();
                    WorkspaceFile? file = Read(path);
                    if (file != null) { return new IncludeResolution(file, attempts, null); }
                }
                return new IncludeResolution(null, attempts, "Include was not found.");
            }
            catch (WorkspaceResourceLimitException error)
            { return new IncludeResolution(null, attempts, error.Message, IncludeFailureKind.ResourceLimit); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException || error is JsonException || error is InvalidOperationException)
            { return new IncludeResolution(null, attempts, "Include resolution failed: " + error.Message, IncludeFailureKind.Error); }
        }
        private static bool Inside(string root, string target)
        { return target.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal); }

        private static string? FindPackage(string root, string? unityIncludeDirectory, string name, List<string> attempts, Func<string, WorkspaceFile?> read, DependencySnapshot? dependencies, CancellationToken cancellation, out string? problem)
        {
            problem = null;
            string embedded = Path.Combine(root, "Packages", name);
            attempts.Add(Path.Combine(embedded, "package.json"));
            // An explicit versioned directory is a physical path, not a manifest package ID.
            // Verify its identity and version without searching/falling back to other versions.
            int separator = name.IndexOf('@');
            if (separator > 0)
            {
                string logicalName = name.Substring(0, separator);
                string exactVersion = name.Substring(separator + 1);
                if (IsSupportedPackageVersion(exactVersion) && MatchesPackage(embedded, logicalName, exactVersion, read, dependencies)) { return embedded; }
                problem = "Exact package directory is missing or has mismatched name/version metadata.";
                return null;
            }
            if (MatchesPackage(embedded, name, null, read, dependencies)) { return embedded; }
            string manifestPath = Path.Combine(root, "Packages", "manifest.json");
            attempts.Add(manifestPath);
            WorkspaceFile manifestFile = read(manifestPath) ?? throw new IOException("Package manifest not found.");
            ManifestMetadata manifest = dependencies != null
                ? dependencies.GetOrParsePackageMetadata(manifestPath, manifestFile, ParseManifest)
                : ParseManifest(manifestFile.Snapshot.Text);
            string? requested = manifest.GetDependency(name);
            string? version = null;
            string? source = null;
            string lockPath = Path.Combine(root, "Packages", "packages-lock.json");
            attempts.Add(lockPath);
            WorkspaceFile? lockFile = read(lockPath);
            if (lockFile != null)
            {
                LockMetadata locked = dependencies != null
                    ? dependencies.GetOrParsePackageMetadata(lockPath, lockFile, ParseLock)
                    : ParseLock(lockFile.Snapshot.Text);
                (version, source) = locked.GetDependency(name);
            }
            // A verified logical embedded directory wins above. Otherwise the resolved
            // embedded lock mapping is authoritative, even when the manifest disagrees.
            // Never reinterpret file:// or fall back to an inconsistent manifest.
            if (source == "embedded")
            {
                string packages = Path.Combine(root, "Packages");
                string? relative = version != null && version.StartsWith("file:", StringComparison.Ordinal) ? version.Substring(5) : null;
                if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.StartsWith("/", StringComparison.Ordinal) || relative.StartsWith("\\", StringComparison.Ordinal) || relative.Contains(':'))
                { problem = "Embedded lock mapping must be a relative path inside project Packages."; return null; }
                string target = Path.GetFullPath(Path.Combine(packages, relative));
                if (!Inside(packages, target)) { problem = "Embedded lock mapping escapes project Packages."; return null; }
                attempts.Add(Path.Combine(target, "package.json"));
                if (MatchesPackage(target, name, null, read, dependencies)) { return target; }
                problem = "Embedded lock package is missing or has a different package name."; return null;
            }
            string? local = requested != null && requested.StartsWith("file:", StringComparison.Ordinal) ? requested : source == "local" ? version : null;
            if (local != null && local.StartsWith("file:", StringComparison.Ordinal))
            {
                if (!TryResolveLocalPackagePath(root, local, out string? path))
                { problem = "Configured local package path is invalid."; return null; }
                attempts.Add(Path.Combine(path!, "package.json"));
                if (MatchesPackage(path!, name, null, read, dependencies)) { return path; }
                problem = "Configured local package is missing or has a different package name."; return null;
            }
            version ??= requested;
            // Registry and Unity 6+ builtin packages (resolved strictly via verified package.json metadata).
            // Git/hash-only packages without a supported version still require an explicit verified mapping.
            if (version == null || !IsSupportedPackageVersion(version) || (source != null && source != "registry" && source != "builtin"))
            { problem = "Package has no supported exact registry version or local mapping."; return null; }
            string cache = Path.Combine(root, "Library", "PackageCache");
            attempts.Add(Path.Combine(cache, name + "@*", "package.json"));
            IReadOnlyList<string> directories = dependencies == null
                ? DependencySnapshot.ListDirectories(cache, name + "@*", cancellation)
                : dependencies.CaptureDirectories(cache, name + "@*", cancellation);
            List<string> matches = new List<string>();
            foreach (string directory in directories)
            {
                cancellation.ThrowIfCancellationRequested();
                if (MatchesPackage(directory, name, version, read, dependencies)) { matches.Add(directory); }
            }
            if (matches.Count == 1) { return matches[0]; }
            if (matches.Count == 0 && source == "builtin" && !string.IsNullOrEmpty(unityIncludeDirectory))
            {
                // Fallback to Unity Editor's BuiltInPackages directory when Library/PackageCache is not yet populated.
                string? resourcesDir = Path.GetDirectoryName(unityIncludeDirectory);
                if (!string.IsNullOrEmpty(resourcesDir))
                {
                    string[] builtInCandidates =
                    {
                        Path.Combine(resourcesDir, "PackageManager", "BuiltInPackages", name),
                        Path.Combine(resourcesDir, "Resources", "PackageManager", "BuiltInPackages", name)
                    };
                    foreach (string builtInDir in builtInCandidates.Distinct(WorkspaceFileProvider.PathComparer))
                    {
                        attempts.Add(Path.Combine(builtInDir, "package.json"));
                        if (MatchesPackage(builtInDir, name, version, read, dependencies)) { return builtInDir; }
                    }
                }
            }
            problem = matches.Count == 0 ? "Matching package version was not found." : "Multiple directories match the locked package version.";
            return null;
        }
        private static bool TryResolveLocalPackagePath(string root, string local, out string? path)
        {
            path = null;
            if (local.StartsWith("file:///", StringComparison.Ordinal))
            {
                if (!Uri.TryCreate(local, UriKind.Absolute, out Uri? fileUri) || !fileUri.IsFile) { return false; }
                path = Path.GetFullPath(fileUri.LocalPath);
                return true;
            }
            if (local.StartsWith("file://", StringComparison.Ordinal))
            {
                string relative = local.Substring(7);
                bool explicitRelative = relative == "." || relative == ".." ||
                    relative.StartsWith("./", StringComparison.Ordinal) || relative.StartsWith("../", StringComparison.Ordinal) ||
                    relative.StartsWith(".\\", StringComparison.Ordinal) || relative.StartsWith("..\\", StringComparison.Ordinal);
                if (!explicitRelative) { return false; }
                path = Path.GetFullPath(Path.Combine(root, "Packages", relative));
                return true;
            }
            if (local.StartsWith("file:", StringComparison.Ordinal))
            {
                string rest = local.Substring(5);
                if (string.IsNullOrWhiteSpace(rest)) { return false; }
                path = Path.GetFullPath(Path.Combine(root, "Packages", rest));
                return true;
            }
            return false;
        }
        internal static bool IsSupportedPackageVersion(string value)
        {
            if (string.IsNullOrEmpty(value) || value.Length > 128) { return false; }
            int plus = value.IndexOf('+');
            string withoutBuild = plus >= 0 ? value.Substring(0, plus) : value;
            if (plus >= 0 && !ValidSemVerTag(value.Substring(plus + 1))) { return false; }
            int dash = withoutBuild.IndexOf('-');
            string core = dash >= 0 ? withoutBuild.Substring(0, dash) : withoutBuild;
            if (dash >= 0 && !ValidSemVerTag(withoutBuild.Substring(dash + 1))) { return false; }
            string[] parts = core.Split('.');
            if (parts.Length < 2 || parts.Length > 4) { return false; }
            foreach (string part in parts)
            {
                if (part.Length == 0 || part.Length > 9) { return false; }
                foreach (char c in part) { if (!char.IsAsciiDigit(c)) { return false; } }
            }
            return true;
        }
        private static bool ValidSemVerTag(string tag)
        {
            if (tag.Length == 0) { return false; }
            string[] segments = tag.Split('.');
            foreach (string segment in segments)
            {
                if (segment.Length == 0) { return false; }
                foreach (char c in segment)
                { if (!char.IsAsciiLetterOrDigit(c) && c != '-') { return false; } }
            }
            return true;
        }
        private static bool MatchesPackage(string directory, string name, string? version, Func<string, WorkspaceFile?> read, DependencySnapshot? dependencies)
        {
            string path = Path.Combine(directory, "package.json");
            WorkspaceFile? file = read(path);
            if (file == null) { return false; }
            PackageMetadata package = dependencies != null
                ? dependencies.GetOrParsePackageMetadata(path, file, ParsePackage)
                : ParsePackage(file.Snapshot.Text);
            return package.Matches(name, version);
        }
        private static (bool Invalid, string? Value) ReadOptionalString(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.String) { return (false, element.GetString()); }
            if (element.ValueKind == JsonValueKind.Null) { return (false, null); }
            return (true, null);
        }
        private static ManifestMetadata ParseManifest(string text)
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) { return new ManifestMetadata(true, false, null); }
            if (!doc.RootElement.TryGetProperty("dependencies", out JsonElement deps)) { return new ManifestMetadata(false, false, null); }
            if (deps.ValueKind != JsonValueKind.Object) { return new ManifestMetadata(false, true, null); }
            var entries = new Dictionary<string, (bool Invalid, string? Value)>(StringComparer.Ordinal);
            foreach (JsonProperty prop in deps.EnumerateObject()) { entries[prop.Name] = ReadOptionalString(prop.Value); }
            return new ManifestMetadata(false, false, entries);
        }
        private static LockMetadata ParseLock(string text)
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) { return new LockMetadata(true, false, null); }
            if (!doc.RootElement.TryGetProperty("dependencies", out JsonElement deps)) { return new LockMetadata(false, false, null); }
            if (deps.ValueKind != JsonValueKind.Object) { return new LockMetadata(false, true, null); }
            var entries = new Dictionary<string, LockEntry>(StringComparer.Ordinal);
            foreach (JsonProperty prop in deps.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Object) { entries[prop.Name] = new LockEntry(true, false, null, false, null); continue; }
                (bool vInvalid, string? v) = prop.Value.TryGetProperty("version", out JsonElement ve) ? ReadOptionalString(ve) : (false, null);
                (bool sInvalid, string? s) = prop.Value.TryGetProperty("source", out JsonElement se) ? ReadOptionalString(se) : (false, null);
                entries[prop.Name] = new LockEntry(false, vInvalid, v, sInvalid, s);
            }
            return new LockMetadata(false, false, entries);
        }
        private static PackageMetadata ParsePackage(string text)
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) { return new PackageMetadata(true, false, null, false, null); }
            (bool nInvalid, string? n) = doc.RootElement.TryGetProperty("name", out JsonElement ne) ? ReadOptionalString(ne) : (false, null);
            (bool vInvalid, string? v) = doc.RootElement.TryGetProperty("version", out JsonElement ve) ? ReadOptionalString(ve) : (false, null);
            return new PackageMetadata(false, nInvalid, n, vInvalid, v);
        }
        private sealed class ManifestMetadata
        {
            private readonly bool rootInvalid;
            private readonly bool dependenciesInvalid;
            private readonly Dictionary<string, (bool Invalid, string? Value)>? entries;
            public ManifestMetadata(bool rootInvalid, bool dependenciesInvalid, Dictionary<string, (bool Invalid, string? Value)>? entries)
            { this.rootInvalid = rootInvalid; this.dependenciesInvalid = dependenciesInvalid; this.entries = entries; }
            public string? GetDependency(string name)
            {
                if (rootInvalid || dependenciesInvalid) { throw new InvalidOperationException("Invalid manifest JSON structure."); }
                if (entries == null || !entries.TryGetValue(name, out var entry)) { return null; }
                if (entry.Invalid) { throw new InvalidOperationException("Invalid manifest dependency value."); }
                return entry.Value;
            }
        }
        private readonly struct LockEntry
        {
            public readonly bool Invalid;
            public readonly bool VersionInvalid;
            public readonly string? Version;
            public readonly bool SourceInvalid;
            public readonly string? Source;
            public LockEntry(bool invalid, bool versionInvalid, string? version, bool sourceInvalid, string? source)
            { Invalid = invalid; VersionInvalid = versionInvalid; Version = version; SourceInvalid = sourceInvalid; Source = source; }
        }
        private sealed class LockMetadata
        {
            private readonly bool rootInvalid;
            private readonly bool dependenciesInvalid;
            private readonly Dictionary<string, LockEntry>? entries;
            public LockMetadata(bool rootInvalid, bool dependenciesInvalid, Dictionary<string, LockEntry>? entries)
            { this.rootInvalid = rootInvalid; this.dependenciesInvalid = dependenciesInvalid; this.entries = entries; }
            public (string? Version, string? Source) GetDependency(string name)
            {
                if (rootInvalid || dependenciesInvalid) { throw new InvalidOperationException("Invalid packages-lock JSON structure."); }
                if (entries == null || !entries.TryGetValue(name, out var entry)) { return (null, null); }
                if (entry.Invalid || entry.VersionInvalid || entry.SourceInvalid) { throw new InvalidOperationException("Invalid packages-lock dependency entry."); }
                return (entry.Version, entry.Source);
            }
        }
        private sealed class PackageMetadata
        {
            private readonly bool rootInvalid;
            private readonly bool nameInvalid;
            private readonly string? name;
            private readonly bool versionInvalid;
            private readonly string? version;
            public PackageMetadata(bool rootInvalid, bool nameInvalid, string? name, bool versionInvalid, string? version)
            { this.rootInvalid = rootInvalid; this.nameInvalid = nameInvalid; this.name = name; this.versionInvalid = versionInvalid; this.version = version; }
            public bool Matches(string expectedName, string? expectedVersion)
            {
                if (rootInvalid || nameInvalid) { throw new InvalidOperationException("Invalid package.json structure."); }
                if (name != expectedName) { return false; }
                if (expectedVersion == null) { return true; }
                if (versionInvalid) { throw new InvalidOperationException("Invalid package.json version."); }
                return version == expectedVersion;
            }
        }
    }
}
