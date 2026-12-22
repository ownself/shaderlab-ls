using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ShaderLab.LanguageServer.Features;
using ShaderLab.LanguageServer.Protocol;

namespace ShaderLab.LanguageServer
{
    public sealed partial class LspServer
    {
        private Task<JsonElement> PrepareRename(JsonElement parameters, CancellationToken token) => RenameResponse(parameters, token, true);
        private Task<JsonElement> Rename(JsonElement parameters, CancellationToken token) => RenameResponse(parameters, token, false);
        internal Action<Analysis.DocumentAnalysis, CancellationToken>? RenameProposalPrepared { get; set; }
        private Task<JsonElement> RenameResponse(JsonElement parameters, CancellationToken token, bool prepare)
        {
            var analysis = GetSingleFileAnalysis(parameters, token);
            int generation = Volatile.Read(ref configurationGeneration);
            var proof = LocalRenameProvider.Prepare(analysis, GetOffset(parameters, analysis.Source), token);
            string? name = prepare ? null : String(parameters, "newName");
            if (proof == null || !prepare && !LocalRenameProvider.CanRename(proof, name!, token))
            {
                if (!prepare) { throw new RpcException(-32602, "Rename is not safe in the supported local scope or the new name is unavailable."); }
                using var empty = JsonDocument.Parse("null"); return Task.FromResult(empty.RootElement.Clone());
            }
            var dependency = analysis.DependencySnapshot;
            connection.ValidateResponseAtCommit(() => generation == Volatile.Read(ref configurationGeneration) &&
                Documents.IsCurrent(analysis.Document.Uri, analysis.Source) && (dependency == null || dependency.IsCurrent(token)));
            // Explicit writer, not reflective serialization: usable by NativeAOT too.
            using var result = BuildObjectParameters(writer =>
            {
                void Range(ShaderLab.Text.TextSpan span)
                {
                    var start = analysis.Source.GetPosition(span.Start); var end = analysis.Source.GetPosition(span.End);
                    writer.WriteStartObject();
                    writer.WriteStartObject("start"); writer.WriteNumber("line", start.Line); writer.WriteNumber("character", start.Character); writer.WriteEndObject();
                    writer.WriteStartObject("end"); writer.WriteNumber("line", end.Line); writer.WriteNumber("character", end.Character); writer.WriteEndObject();
                    writer.WriteEndObject();
                }
                if (prepare)
                { writer.WritePropertyName("range"); Range(proof.Selection); writer.WriteString("placeholder", proof.Target.Name); }
                else
                {
                    writer.WriteStartArray("documentChanges"); writer.WriteStartObject();
                    writer.WriteStartObject("textDocument"); writer.WriteString("uri", analysis.Document.Uri); writer.WriteNumber("version", analysis.Source.Version); writer.WriteEndObject();
                    writer.WriteStartArray("edits");
                    foreach (var span in proof.Spans)
                    {
                        token.ThrowIfCancellationRequested(); writer.WriteStartObject(); writer.WritePropertyName("range"); Range(span);
                        writer.WriteString("newText", name); writer.WriteEndObject();
                    }
                    writer.WriteEndArray(); writer.WriteEndObject(); writer.WriteEndArray();
                }
            });
            RenameProposalPrepared?.Invoke(analysis, token);
            token.ThrowIfCancellationRequested();
            return Task.FromResult(result.RootElement.Clone());
        }
    }
}
