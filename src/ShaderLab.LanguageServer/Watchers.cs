using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer
{
    public sealed partial class LspServer
    {
        private const string WatchGlob = "**/*.{shader,hlsl,cginc,cg,compute,json,txt,exe}";
        private const int MaximumWatchRoots = 64;
        private bool supportsWatchRegistration;
        private bool supportsRelativeWatchPatterns;
        private bool watcherPending;
        private bool watcherFallbackLogged;
        private string? workspaceRoot;
        private string? ownedWatcherId;
        private bool watcherCoverageConfirmed;
        private string[] activeWatchRoots = Array.Empty<string>();
        private string[]? attemptedWatchRoots;
        private int watcherRevision;

        private string[] CaptureWatchRoots()
        {
            var roots = new HashSet<string>(WorkspaceFileProvider.PathComparer);
            if (supportsRelativeWatchPatterns && includeConfiguration != null)
            {
                void Add(string root) { roots.Add(Path.TrimEndingDirectorySeparator(WorkspaceFileProvider.Normalize(root))); }
                Add(includeConfiguration.ProjectRoot);
                foreach (string root in includeConfiguration.SearchDirectories) { Add(root); }
                if (includeConfiguration.UnityIncludeDirectory != null) { Add(includeConfiguration.UnityIncludeDirectory); }
            }
            if (supportsRelativeWatchPatterns && includeMode == "auto")
            {
                // Retain a known candidate even after marker deletion, without claiming it verified.
                string? candidate = unityProjectRoot ?? workspaceRoot;
                if (candidate != null) { roots.Add(candidate); }
                foreach (string editor in editorPaths) { roots.Add(Path.GetDirectoryName(UnityEnvironment.NormalizeEditorExecutable(editor))!); }
            }
            if (roots.Count > MaximumWatchRoots)
            { WriteLog("File watcher root limit (64) exceeded; omitted roots require shaderlab.rescanDependencies."); }
            return roots.OrderBy(root => root, WorkspaceFileProvider.PathComparer).Take(MaximumWatchRoots).ToArray();
        }

        private void RetireWatchers()
        {
            watcherPending = false;
            attemptedWatchRoots = null;
            ownedWatcherId = null;
            watcherCoverageConfirmed = false;
            activeWatchRoots = Array.Empty<string>();
        }

        private async Task RegisterWatchers(CancellationToken token)
        {
            if (State != ServerState.Running) { return; }
            if (includeConfiguration == null && workspaceRoot == null && ownedWatcherId == null) { return; }
            if (!watcherFallbackLogged && (!supportsWatchRegistration || !supportsRelativeWatchPatterns))
            {
                WriteLog(!supportsWatchRegistration
                    ? "Client does not support dynamic file watchers; use shaderlab.rescanDependencies for saved dependency changes."
                    : "Client does not support relative file watchers; only workspace glob coverage is requested. External roots require shaderlab.rescanDependencies.");
                watcherFallbackLogged = true;
            }
            if (!supportsWatchRegistration || watcherPending) { return; }
            string[] roots = CaptureWatchRoots();
            string? markerRoot = supportsRelativeWatchPatterns && includeMode == "auto" ? unityProjectRoot ?? workspaceRoot : null;
            if (markerRoot != null && !roots.Contains(markerRoot, WorkspaceFileProvider.PathComparer)) { markerRoot = null; }
            string[] identity = markerRoot == null ? roots : roots.Concat(new[] { "unity-markers:" + markerRoot }).ToArray();
            bool Same(string[] left, string[] right) => left.SequenceEqual(right, WorkspaceFileProvider.PathComparer);
            if (attemptedWatchRoots != null && Same(attemptedWatchRoots, identity)) { return; }
            if (watcherCoverageConfirmed && Same(activeWatchRoots, identity)) { attemptedWatchRoots = identity; return; }
            attemptedWatchRoots = identity;
            watcherPending = true;
            try
            {
                if (ownedWatcherId != null)
                {
                    string obsoleteId = ownedWatcherId;
                    watcherCoverageConfirmed = false;
                    using JsonDocument parameters = BuildObjectParameters(writer =>
                    {
                        // LSP's UnregistrationParams intentionally uses this historical spelling.
                        writer.WriteStartArray("unregisterations"); writer.WriteStartObject();
                        writer.WriteString("id", obsoleteId); writer.WriteString("method", "workspace/didChangeWatchedFiles");
                        writer.WriteEndObject(); writer.WriteEndArray();
                    });
                    await connection.RequestClientAsync("client/unregisterCapability", parameters.RootElement, async (success, responseToken) =>
                    {
                        if (State != ServerState.Running) { return; }
                        watcherPending = false;
                        watcherCoverageConfirmed = false;
                        if (!success) { WriteLog("Client could not confirm watcher cleanup; registration ID retained and new registration blocked. Use shaderlab.rescanDependencies for data recovery, not watcher cleanup."); return; }
                        ownedWatcherId = null; activeWatchRoots = Array.Empty<string>(); attemptedWatchRoots = null;
                        await RegisterWatchers(responseToken).ConfigureAwait(false);
                    }, token).ConfigureAwait(false);
                }
                else
                {
                    string id = "shaderlab-files-" + ++watcherRevision;
                    using JsonDocument parameters = BuildObjectParameters(writer =>
                    {
                        writer.WriteStartArray("registrations"); writer.WriteStartObject(); writer.WriteString("id", id);
                        writer.WriteString("method", "workspace/didChangeWatchedFiles"); writer.WriteStartObject("registerOptions"); writer.WriteStartArray("watchers");
                        writer.WriteStartObject(); writer.WriteString("globPattern", WatchGlob); writer.WriteNumber("kind", 7); writer.WriteEndObject();
                        foreach (string root in roots)
                        {
                            writer.WriteStartObject(); writer.WriteStartObject("globPattern");
                            writer.WriteString("baseUri", new Uri(root).AbsoluteUri); writer.WriteString("pattern", WatchGlob);
                            writer.WriteEndObject(); writer.WriteNumber("kind", 7); writer.WriteEndObject();
                        }
                        if (markerRoot != null)
                        {
                            foreach (string marker in new[] { "Assets", "Packages", "ProjectSettings" })
                            {
                                writer.WriteStartObject(); writer.WriteStartObject("globPattern");
                                writer.WriteString("baseUri", new Uri(markerRoot).AbsoluteUri); writer.WriteString("pattern", marker);
                                writer.WriteEndObject(); writer.WriteNumber("kind", 7); writer.WriteEndObject();
                            }
                        }
                        writer.WriteEndArray(); writer.WriteEndObject(); writer.WriteEndObject(); writer.WriteEndArray();
                    });
                    // A failed write or error response cannot prove the client applied nothing.
                    ownedWatcherId = id;
                    watcherCoverageConfirmed = false;
                    await connection.RequestClientAsync("client/registerCapability", parameters.RootElement, async (success, responseToken) =>
                    {
                        if (State != ServerState.Running) { return; }
                        watcherPending = false;
                        if (success) { watcherCoverageConfirmed = true; activeWatchRoots = identity; }
                        else { WriteLog("Client rejected file watcher registration; application state is uncertain and ID retained for cleanup. Use shaderlab.rescanDependencies for data recovery."); }
                        // Reconcile against current configuration, not the generation that sent the request.
                        await RegisterWatchers(responseToken).ConfigureAwait(false);
                    }, token).ConfigureAwait(false);
                }
            }
            catch
            {
                watcherPending = false;
                WriteLog("File watcher request could not be confirmed; owned ID retained for cleanup. Use shaderlab.rescanDependencies for data recovery.");
                throw;
            }
        }

        private static JsonDocument BuildObjectParameters(Action<Utf8JsonWriter> write)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream)) { writer.WriteStartObject(); write(writer); writer.WriteEndObject(); }
            return JsonDocument.Parse(stream.ToArray());
        }
    }
}
