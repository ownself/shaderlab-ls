using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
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
            UnityEnvironmentResult discovered = UnityEnvironment.Discover(unityProjectRoot, editorPaths, token);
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
            includeConfiguration = UnityEnvironment.IsProject(unityProjectRoot) ? new IncludeConfiguration(unityProjectRoot, unityIncludeDirectory: unityEnvironment.UnityIncludeDirectory, analysisProfile: analysisProfile, analysisVariant: analysisVariant, defineContinuationPolicy: ShaderLab.Preprocessing.DefineContinuationPolicy.UnityObjectDefineContinuation) : null;
            dependencyCaptures.Clear(); capturedAnalyses.Clear(); entryDependencies.Clear(); analyses.InvalidateAllAttachments();
            Interlocked.Increment(ref configurationGeneration);
            RestartIndex();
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
                writer.WriteString("editorSource", "Windows Unity.exe ProductVersion");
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
