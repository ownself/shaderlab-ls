using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer
{
    public sealed partial class LspServer
    {
        private string includeMode = "auto";
        private string[] editorPaths = Array.Empty<string>();
        private string? unityProjectRoot;
        private UnityEnvironmentResult? unityEnvironment;
        private string? environmentIdentity;
        private string? degradedNoticeEnvironmentIdentity;

        private void RefreshEnvironment(string? documentUri, CancellationToken token, bool force = false)
        {
            if (includeMode != "auto") { return; }
            string? path = Uri.TryCreate(documentUri, UriKind.Absolute, out Uri? uri) && uri.IsFile ? uri.LocalPath : null;
            if (unityProjectRoot == null)
            {
                string? ancestor = path == null ? null : UnityEnvironment.FindProject(path, token);
                unityProjectRoot = ancestor ?? (workspaceRoot != null && UnityEnvironment.IsProject(workspaceRoot) &&
                    (path == null || UnityEnvironment.Owns(workspaceRoot, path)) ? workspaceRoot : null);
            }
            if (unityProjectRoot == null) { return; }
            // Read actual metadata, not only length/mtime: saved same-stamp edits must
            // invalidate the effective configuration just like source dependencies.
            UnityEnvironmentResult discovered = UnityEnvironment.DiscoverWithHubFallback(unityProjectRoot, editorPaths, token: token);
            string versionContent;
            try { versionContent = UnityEnvironment.ReadBounded(Path.Combine(unityProjectRoot, "ProjectSettings", "ProjectVersion.txt")); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { versionContent = "unreadable"; }
            using JsonDocument identityDocument = BuildObjectParameters(writer =>
            {
                writer.WriteString("versionContent", versionContent); writer.WriteString("root", discovered.ProjectRoot); writer.WriteString("version", discovered.Version);
                writer.WriteString("editor", discovered.EditorPath); writer.WriteString("includes", discovered.UnityIncludeDirectory);
                writer.WriteBoolean("markers", UnityEnvironment.IsProject(unityProjectRoot));
                writer.WriteStartArray("reasons"); foreach (string reason in discovered.Reasons) { writer.WriteStringValue(reason); } writer.WriteEndArray();
            });
            string identity = identityDocument.RootElement.GetRawText();
            if (!force && identity == environmentIdentity) { return; }
            unityEnvironment = discovered;
            environmentIdentity = identity;
            if (discovered.UnityIncludeDirectory != null) { degradedNoticeEnvironmentIdentity = null; }
            includeConfiguration = UnityEnvironment.IsProject(unityProjectRoot) ? new IncludeConfiguration(unityProjectRoot, unityIncludeDirectory: unityEnvironment.UnityIncludeDirectory, analysisProfile: analysisProfile, analysisVariant: analysisVariant, defineContinuationPolicy: ShaderLab.Preprocessing.DefineContinuationPolicy.UnityObjectDefineContinuation) : null;
            dependencyCaptures.Clear(); capturedAnalyses.Clear(); entryDependencies.Clear(); analyses.InvalidateAllAttachments();
            Interlocked.Increment(ref configurationGeneration);
            RestartIndex();
        }

        internal static bool IsLikelyUnityBuiltinInclude(string rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) { return false; }
            string trimmed = rawPath.Trim();
            if (trimmed.Length >= 2 && ((trimmed[0] == '"' && trimmed[trimmed.Length - 1] == '"') || (trimmed[0] == '<' && trimmed[trimmed.Length - 1] == '>')))
            {
                trimmed = trimmed.Substring(1, trimmed.Length - 2).Trim();
            }
            if (trimmed.Length == 0 || trimmed.IndexOf('/') >= 0 || trimmed.IndexOf('\\') >= 0) { return false; }
            return trimmed.EndsWith(".cginc", StringComparison.OrdinalIgnoreCase) ||
                trimmed.EndsWith(".glslinc", StringComparison.OrdinalIgnoreCase);
        }

        private Task? MaybeNotifyMissingUnityIncludesAsync(DocumentAnalysis? analysis, CancellationToken token)
        {
            if (analysis == null || includeMode != "auto" || unityProjectRoot == null || includeConfiguration == null ||
                includeConfiguration.UnityIncludeDirectory != null || ForeignUnityDocument(analysis.Document.Uri))
            { return null; }
            string? identity = environmentIdentity;
            if (identity == null || string.Equals(degradedNoticeEnvironmentIdentity, identity, StringComparison.Ordinal))
            { return null; }
            string? missingHeader = null;
            foreach (var route in analysis.RoutedEntries)
            {
                if (route.Preprocessing.Status != ShaderLab.Preprocessing.GuardedAnalysisStatus.DependencyFailure) { continue; }
                foreach (var gap in route.Preprocessing.DependencyGaps)
                {
                    if (IsLikelyUnityBuiltinInclude(gap.Path))
                    {
                        missingHeader = gap.Path;
                        break;
                    }
                }
                if (missingHeader != null) { break; }
            }
            if (missingHeader == null) { return null; }
            degradedNoticeEnvironmentIdentity = identity;
            int generation = Volatile.Read(ref configurationGeneration);
            string message = "ShaderLab LS: Unity CGIncludes not found (e.g. " + missingHeader +
                "). Project and Packages features remain available, while built-in engine headers are degraded. Configure 'shaderlab.unity.editorPaths' or set UNITY_EDITOR_PATH for full support.";
            using JsonDocument payload = BuildObjectParameters(writer =>
            {
                writer.WriteNumber("type", 3); // MessageType.Info
                writer.WriteString("message", message);
            });
            return connection.NotifyAsync("window/showMessage", payload.RootElement.Clone(), token,
                () => generation == Volatile.Read(ref configurationGeneration) && string.Equals(environmentIdentity, identity, StringComparison.Ordinal));
        }

        private bool ForeignUnityDocument(string uri)
        {
            if (includeMode != "auto" || unityProjectRoot == null || !Uri.TryCreate(uri, UriKind.Absolute, out Uri? file) || !file.IsFile) { return false; }
            string? project = UnityEnvironment.FindProject(file.LocalPath);
            // External headers may use this client's known owner; foreign projects never do.
            return project != null && !WorkspaceFileProvider.PathComparer.Equals(project, unityProjectRoot);
        }

        private JsonElement EnvironmentStatus(JsonElement parameters, CancellationToken token)
        {
            string? documentUri = null;
            if (parameters.TryGetProperty("arguments", out JsonElement arguments))
            {
                if (arguments.ValueKind != JsonValueKind.Array || arguments.GetArrayLength() > 1) { throw new Protocol.RpcInvalidParamsException(); }
                if (arguments.GetArrayLength() == 1)
                { if (arguments[0].ValueKind != JsonValueKind.String) { throw new Protocol.RpcInvalidParamsException(); } documentUri = arguments[0].GetString(); }
            }
            RefreshEnvironment(documentUri, token);
            using JsonDocument result = BuildObjectParameters(writer =>
            {
                WriteProfileStatus(writer, includeConfiguration != null && (documentUri == null || !ForeignUnityDocument(documentUri)));
                writer.WriteString("mode", includeMode);
                writer.WriteString("rootSource", includeMode == "explicit" ? "includes.projectRoot" : "verified Unity markers (workspace/document ancestors)");
                writer.WriteString("projectRoot", includeConfiguration?.ProjectRoot);
                writer.WriteString("versionSource", "ProjectSettings/ProjectVersion.txt");
                writer.WriteString("version", unityEnvironment?.Version);
                writer.WriteString("editorSource", "Unity Editor metadata (PE ProductVersion / Info.plist / Data/Version.txt; explicit editorPaths or UNITY_EDITOR_PATH / Unity Hub fallback)");
                writer.WriteString("editorPath", unityEnvironment?.EditorPath);
                writer.WriteString("unityIncludeDirectory", includeConfiguration?.UnityIncludeDirectory);
                writer.WriteBoolean("disabled", includeMode == "disabled");
                writer.WriteBoolean("foreignProject", documentUri != null && ForeignUnityDocument(documentUri));
                writer.WriteStartArray("reasons");
                if (includeMode == "auto" && unityEnvironment == null) { writer.WriteStringValue("No verified Unity project root."); }
                if (includeMode == "auto" && unityEnvironment != null) { foreach (string reason in unityEnvironment.Reasons) { writer.WriteStringValue(reason); } }
                if (documentUri != null && ForeignUnityDocument(documentUri)) { writer.WriteStringValue("Foreign Unity project: automatic includes refused; use a separate client."); }
                writer.WriteEndArray();
            });
            return result.RootElement.Clone();
        }
    }
}
