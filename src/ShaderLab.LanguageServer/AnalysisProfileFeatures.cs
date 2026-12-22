using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.Preprocessing;
using ShaderLab.Workspaces;
using ShaderLab.LanguageServer.Protocol;

namespace ShaderLab.LanguageServer
{
    public sealed partial class LspServer
    {
        private AnalysisProfile analysisProfile = AnalysisProfile.D3D11;
        private string profileSource = "default";
        private EditorAnalysisVariant analysisVariant = EditorAnalysisVariant.Editor;
        private bool variantExplicit;

        private void WriteProfileStatus(Utf8JsonWriter writer, bool applied)
        {
            writer.WriteString("analysisProfile", analysisProfile.Name);
            writer.WriteString("analysisMode", analysisVariant.Mode);
            writer.WriteString("analysisPlatform", analysisVariant.Platform);
            writer.WriteString("variantIdentity", analysisVariant.Identity);
            writer.WriteString("defineContinuationPolicy", (includeConfiguration?.DefineContinuationPolicy ?? ShaderLab.Preprocessing.DefineContinuationPolicy.Strict).ToString());
            writer.WriteBoolean("initialEnvironmentClosed", analysisVariant.Mode == "editor" || includeConfiguration?.UndefinedMacrosAreZero == true);
            writer.WriteString("interpretation", "Editor assumptions, not Unity build facts; References cover the selected environment only. Program applicability is checked lazily; editor starts closed (unseeded macros absent); symbolic starts open unless legacy undefinedMacrosAreZero is enabled. Source define/undef executes sequentially. Requested target overrides are not effective Program metadata.");
            writer.WriteBoolean("variantModeExplicit", variantExplicit);
            writer.WriteBoolean("configurationAccepted", true);
            writer.WriteString("programApplicability", "Checked per Program; inspect reference rejectionDetails for conflicts.");
            writer.WriteStartObject("variantDefinedMacros");
            foreach (var seed in analysisVariant.InitialMacros()) { if (seed.State == InitialMacroState.DefinedOne) { writer.WriteNumber(seed.Name, seed.Value); } }
            writer.WriteEndObject();
            writer.WriteStartArray("variantUndefinedMacros");
            foreach (var seed in analysisVariant.InitialMacros()) { if (seed.State == InitialMacroState.Undefined) { writer.WriteStringValue(seed.Name); } }
            writer.WriteEndArray();
            writer.WriteString("profileSource", profileSource);
            writer.WriteBoolean("profileApplied", applied);
            writer.WriteStartObject("definedMacros");
            if (applied) { foreach (var seed in analysisProfile.InitialMacros) { if (seed.State == InitialMacroState.DefinedOne) { writer.WriteNumber(seed.Name, 1); } } }
            writer.WriteEndObject();
            writer.WriteStartArray("undefinedMacros");
            if (applied) { foreach (var seed in analysisProfile.InitialMacros) { if (seed.State == InitialMacroState.Undefined) { writer.WriteStringValue(seed.Name); } } }
            writer.WriteEndArray();
        }

        internal async Task<JsonElement> SetAnalysisVariant(JsonElement parameters, CancellationToken token)
        {
            var args = Property(parameters, "arguments");
            if (args.ValueKind != JsonValueKind.Array || args.GetArrayLength() != 1) { throw new RpcInvalidParamsException(); }
            using var settings = JsonDocument.Parse("{\"unity\":{\"analysisVariant\":" + args[0].GetRawText() + "}}");
            var before = analysisVariant.Identity;
            if (!ApplyConfiguration(settings.RootElement)) {
                // An equivalent configuration is valid, but malformed values must still fail.
                try { _ = EditorAnalysisVariant.Parse(args[0]); } catch (System.Exception error) when (error is System.ArgumentException || error is System.InvalidOperationException || error is System.FormatException) { throw new RpcInvalidParamsException(); }
            }
            foreach (var document in Documents.CaptureAll()) { await Publish(document.Uri, token).ConfigureAwait(false); }
            using var result = BuildObjectParameters(w => { WriteProfileStatus(w, includeConfiguration != null); w.WriteBoolean("changed", before != analysisVariant.Identity); });
            return result.RootElement.Clone();
        }

        internal async Task<JsonElement> SetAnalysisProfile(JsonElement parameters, CancellationToken token)
        {
            JsonElement arguments = Property(parameters, "arguments");
            if (arguments.ValueKind != JsonValueKind.Array || arguments.GetArrayLength() != 1 || arguments[0].ValueKind != JsonValueKind.String) { throw new RpcInvalidParamsException(); }
            AnalysisProfile selected = AnalysisProfile.Parse(arguments[0].GetString()) ?? throw new RpcInvalidParamsException();
            var variant = variantExplicit ? analysisVariant : analysisVariant.WithMode(selected == AnalysisProfile.Symbolic ? "symbolic" : "editor");
            bool changed = selected != analysisProfile || variant.Identity != analysisVariant.Identity;
            analysisVariant = variant;
            analysisProfile = selected; profileSource = "session";
            if (changed)
            {
                includeConfiguration = includeConfiguration?.WithProfile(selected).WithVariant(analysisVariant);
                Interlocked.Increment(ref configurationGeneration);
                dependencyCaptures.Clear(); capturedAnalyses.Clear(); entryDependencies.Clear(); analyses.InvalidateAllAttachments();
                RestartIndex();
                foreach (var document in Documents.CaptureAll()) { await Publish(document.Uri, token).ConfigureAwait(false); }
            }
            using JsonDocument result = BuildObjectParameters(writer => { WriteProfileStatus(writer, includeConfiguration != null); writer.WriteBoolean("changed", changed); });
            return result.RootElement.Clone();
        }
    }
}
