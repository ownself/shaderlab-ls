using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.LanguageServer.Analysis;
using ShaderLab.LanguageServer.Protocol;
using ShaderLab.Workspaces;

namespace ShaderLab.LanguageServer
{
    public sealed partial class LspServer
    {
        private WorkspaceIndexConfiguration? indexConfiguration;
        private WorkspaceReferenceIndex? referenceIndex;
        private long indexGeneration;
        internal bool IndexBuildPaused { get; set; }
        internal Action? ReferenceResponsePrepared { get; set; }
        private static WorkspaceIndexConfiguration? ParseIndexConfiguration(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Null) { return null; }
            RequireObject(value);
            string[] Paths(string name, bool required)
            {
                if (!value.TryGetProperty(name, out var paths))
                { if (required) { throw new RpcInvalidParamsException(); } return Array.Empty<string>(); }
                if (paths.ValueKind != JsonValueKind.Array || paths.GetArrayLength() > 64) { throw new RpcInvalidParamsException(); }
                var result = new List<string>();
                foreach (var path in paths.EnumerateArray())
                {
                    if (path.ValueKind != JsonValueKind.String || !Path.IsPathFullyQualified(path.GetString()!))
                    { throw new RpcInvalidParamsException(); }
                    result.Add(path.GetString()!);
                }
                return result.ToArray();
            }
            string strategy = value.TryGetProperty("strategy", out var strategyValue) && strategyValue.ValueKind == JsonValueKind.String
                ? strategyValue.GetString()! : "onDemand";
            if (strategy != "legacy" && strategy != "onDemand" || value.TryGetProperty("strategy", out strategyValue) && strategyValue.ValueKind != JsonValueKind.String)
            { throw new RpcInvalidParamsException(); }
            try
            { return new WorkspaceIndexConfiguration(new WorkspaceIndexScope(Paths("roots", true), Paths("excludedSubtrees", false)), Paths("editableRoots", false), value.TryGetProperty("performanceTest", out var perf) && perf.GetBoolean(), strategy == "onDemand"); }
            catch (ArgumentException) { throw new RpcInvalidParamsException(); }
        }
        private void RetireIndex()
        {
            indexGeneration++;
            connection.SetIdleWork(null);
            referenceIndex?.Dispose(); referenceIndex = null;
        }
        private void RestartIndex() => RestartIndexCore(false);
        private void RestartIndexCore(bool preserveContexts, string? changedUri = null)
        {
            if (preserveContexts && referenceIndex?.Completed == true && changedUri != null &&
                Uri.TryCreate(changedUri, UriKind.Absolute, out var changedFile) && changedFile.IsFile &&
                referenceIndex.IsUnaffectedBy(changedFile.LocalPath))
            {
                return;
            }
            WorkspaceReferenceIndex? retained = null;
            if (preserveContexts && referenceIndex?.Completed == true)
            {
                indexGeneration++; // Retire superseded progress before invoking its callback.
                connection.SetIdleWork(null);
                if (referenceIndex.RefreshOnDemand(CancellationToken.None)) { retained = referenceIndex; indexGeneration++; }
            }
            if (retained == null) { RetireIndex(); }
            if (State != ServerState.Running || indexConfiguration == null) { return; }
            try
            {
                var pending = retained ?? new WorkspaceReferenceIndex(new WorkspaceFileProvider(Documents, indexConfiguration.SourceLimit), indexConfiguration, includeConfiguration ?? new IncludeConfiguration(indexConfiguration.Scope.Roots[0], analysisProfile: analysisProfile, analysisVariant: analysisVariant), includeMode == "auto" ? unityProjectRoot : null);
                referenceIndex = pending;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                bool ended = false;
                long buildGeneration = indexGeneration;
                bool reportProgress = indexConfiguration.PerformanceTest;
                bool onDemand = indexConfiguration.OnDemand;
                void Progress(string state)
                {
                    if (!reportProgress) { return; }
                    using var payload = BuildObjectParameters(writer =>
                    {
                        writer.WriteString("state", state); writer.WriteNumber("elapsedMs", clock.ElapsedMilliseconds);
                        writer.WriteNumber("generation", buildGeneration);
                        writer.WriteString("phase", onDemand ? "discovery" : "legacyBuild");
                        writer.WriteString("coverage", "Unknown");
                        writer.WriteNumber("sources", pending.SourceCount); writer.WriteString("gaps", pending.Gaps.ToString());
                        writer.WriteString("reason", pending.StopReason);
                        writer.WriteNumber("workingSetBytes", System.Diagnostics.Process.GetCurrentProcess().WorkingSet64);
                    });
                    connection.NotifyAsync("shaderlab/indexProgress", payload.RootElement.Clone(), CancellationToken.None, () => buildGeneration == indexGeneration).GetAwaiter().GetResult();
                }
                bool started = false;
                connection.SetIdleWork(cancellation =>
                {
                    try
                    {
                        if (IndexBuildPaused) { cancellation.ThrowIfCancellationRequested(); return true; }
                        if (!started) { started = true; Progress("started"); }
                        bool more = pending.Step(cancellation);
                        if (!more) { ended = true; Progress(pending.Completed ? (onDemand ? "discoveryReady" : "finished") : "stopped"); }
                        return more;
                    }
                    catch { ended = true; Progress("stopped"); throw; }
                }, () => { pending.RetireBuild(); if (!ended) { ended = true; Progress("cancelled"); } });
            }
            catch (Exception error) when (error is IOException || error is ArgumentException)
            { WriteLog("Workspace index unavailable: " + error.Message); }
        }
        internal WorkspaceReferenceResult QueryIndexedReferences(string uri, int offset, bool includeDeclaration, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            return referenceIndex?.Query(uri, offset, includeDeclaration, token) ??
                new WorkspaceReferenceResult(Array.Empty<IndexedReference>(), IndexCoverageGap.DiscoveryIncomplete | IndexCoverageGap.NoContexts,
                    indexConfiguration == null ? ReferenceQueryState.Disabled : ReferenceQueryState.Building);
        }
        private Task<JsonElement> References(JsonElement parameters, CancellationToken token) => ReferenceResponse(parameters, token, false);
        private Task<JsonElement> ReferenceResponse(JsonElement parameters, CancellationToken token, bool status)
        {
            string uri = String(Property(parameters, "textDocument"), "uri");
            var context = Property(parameters, "context");
            var include = Property(context, "includeDeclaration");
            if (include.ValueKind != JsonValueKind.True && include.ValueKind != JsonValueKind.False) { throw new RpcInvalidParamsException(); }
            RefreshEnvironment(uri, token);
            string? environment = environmentIdentity;
            int generation = System.Threading.Volatile.Read(ref configurationGeneration);
            long queryGeneration = indexGeneration;
            var index = referenceIndex;
            var opened = Documents.Get(uri);
            CurrentDocumentReferences? current = null;
            bool currentSuppliedResult = false;
            var source = index?.Source(uri) ?? opened?.Snapshot;
            Position(Property(parameters, "position")); // Validate shape even while disabled/building.
            var result = source == null && index?.DiscoveryFailureReason == null ? new WorkspaceReferenceResult(Array.Empty<IndexedReference>(), IndexCoverageGap.DiscoveryIncomplete | IndexCoverageGap.NoContexts,
                    indexConfiguration == null ? ReferenceQueryState.Disabled : index?.Completed == true ? ReferenceQueryState.UnresolvedTarget : ReferenceQueryState.Building)
                : QueryIndexedReferences(uri, source == null ? 0 : GetOffset(parameters, source), include.GetBoolean(), token);
            if (opened != null && Uri.TryCreate(uri, UriKind.Absolute, out var currentUri) && currentUri.IsFile)
            {
                var provider = new WorkspaceFileProvider(Documents);
                var file = provider.Read(currentUri.LocalPath);
                if (file != null)
                {
                    var analysis = new DocumentAnalysis(opened, token, true);
                    current = new CurrentDocumentReferences(file, analysis, provider,
                        includeConfiguration ?? new IncludeConfiguration(Path.GetDirectoryName(currentUri.LocalPath)!, analysisProfile: analysisProfile, analysisVariant: analysisVariant),
                        GetOffset(parameters, opened.Snapshot), include.GetBoolean(), token,
                        indexConfiguration != null ? indexConfiguration.SourceLimit : 256 * 1024,
                        onDemand: indexConfiguration == null || indexConfiguration.OnDemand);
                    ReferenceFallbackAnalyzed?.Invoke(analysis.EmbeddedHlsl.Count, current.Rejections.GetValueOrDefault("programBuilds"));
                    if (current.Result.State != ReferenceQueryState.UnresolvedTarget &&
                        (current.Scope == "currentOwner" || index == null || !index.Completed)) { result = current.Result; currentSuppliedResult = true; }
                    else if (index?.Completed == true) { current = null; }
                }
            }
            var projectionClock = System.Diagnostics.Stopwatch.StartNew();
            var locations = new List<Location>();
            foreach (var reference in result.References)
            {
                token.ThrowIfCancellationRequested();
                var original = current?.Source(reference.Uri) ?? index?.Source(reference.Uri);
                if (original != null) { locations.Add(new Location { Uri = reference.Uri, Range = LspRange.From(original, reference.Span) }); }
            }
            if (current != null) { current.Timings["projectionMs"] = projectionClock.Elapsed.TotalMilliseconds; }
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(index, referenceIndex)) { locations.Clear(); }
            connection.ValidateResponseAtCommit(() =>
            {
                RefreshEnvironment(uri, token);
                return queryGeneration == indexGeneration && generation == System.Threading.Volatile.Read(ref configurationGeneration) &&
                    environment == environmentIdentity && ReferenceEquals(index, referenceIndex) && ReferenceEquals(opened, Documents.Get(uri)) &&
                    (current == null || ReferenceEquals(opened, Documents.Get(uri)) && current.IsCurrent(token)) &&
                    (currentSuppliedResult || index == null || (index.DiscoveryFailureReason != null
                        ? index.CanCommitDiscoveryFailure(result, token)
                        : source == null || result.State == ReferenceQueryState.Stale || result.State == ReferenceQueryState.Building || index.IsCurrent(token)));
            });
            ReferenceResponsePrepared?.Invoke();
            string state = result.State.ToString();
            WriteLog("Workspace references: scope=agreed; state=" + state + "; gaps=" + result.Gaps + "; locations=" + locations.Count);
            if (status)
            {
                using var document = BuildObjectParameters(writer =>
                {
                    WriteProfileStatus(writer, true);
                    writer.WriteString("resultProvider", currentSuppliedResult ? "currentDocument" : "workspaceIndex");
                    if (!currentSuppliedResult && index?.SelectedTargetUri != null) { writer.WriteString("selectedTargetUri", index.SelectedTargetUri); }
                    writer.WriteString("scope", current?.Result.State != ReferenceQueryState.UnresolvedTarget && current != null ? current.Scope : "agreed"); writer.WriteString("state", state);
                    if (current != null || index != null)
                    {
                        writer.WriteStartObject("timingsMs");
                        foreach (var timing in current?.Timings ?? index!.Timings) { writer.WriteNumber(timing.Key, timing.Value); }
                        writer.WriteEndObject();
                        writer.WriteStartArray("rejectionDetails");
                        foreach (var detail in (current?.RejectionDetails ?? index!.RejectionDetails).Items)
                        {
                            writer.WriteStartObject(); writer.WriteString("stage", detail.Stage);
                            writer.WriteString("reason", detail.Reason);
                            if (detail.Uri != null)
                            {
                                writer.WriteString("uri", detail.Uri);
                                writer.WriteStartObject("span");
                                writer.WriteNumber("start", detail.Span!.Value.Start);
                                writer.WriteNumber("length", detail.Span.Value.Length);
                                writer.WriteEndObject();
                                writer.WriteString("failureKind", detail.FailureKind);
                                writer.WriteString("condition", detail.Condition);
                            }
                            writer.WriteEndObject();
                        }
                        writer.WriteEndArray();
                        writer.WriteStartObject("rejections");
                        foreach (var rejection in current?.Rejections ?? index!.Rejections) { writer.WriteNumber(rejection.Key, rejection.Value); }
                        writer.WriteEndObject();
                    }
                    writer.WriteNumber("generation", queryGeneration);
                    writer.WriteString("phase", result.State == ReferenceQueryState.Building ? "discovery" : "queryAnalysis");
                    writer.WriteString("coverage", state);
                    writer.WriteString("reason", currentSuppliedResult ? null : index?.DiscoveryFailureReason);
                    writer.WriteString("gaps", result.Gaps.ToString()); writer.WriteNumber("count", locations.Count);
                });
                return Task.FromResult(document.RootElement.Clone());
            }
            return Task.FromResult(JsonSerializer.SerializeToElement(locations, LanguageJsonContext.Default.ListLocation));
        }
        internal Action<int, int>? ReferenceFallbackAnalyzed { get; set; }
        internal string? IndexDiscoveryFailureReason => referenceIndex?.DiscoveryFailureReason;
        internal bool IndexCompleted => referenceIndex?.Completed == true;
    }
}
