using System.Collections.Generic;
using System.Text.Json.Serialization;
using ShaderLab.Text;

namespace ShaderLab.LanguageServer.Protocol
{
    public sealed class LspPosition
    {
        public int Line { get; set; }
        public int Character { get; set; }
        public static LspPosition From(TextPosition value) { return new LspPosition { Line = value.Line, Character = value.Character }; }
    }
    public sealed class LspRange
    {
        public LspPosition Start { get; set; } = new LspPosition();
        public LspPosition End { get; set; } = new LspPosition();
        public static LspRange From(TextSnapshot source, TextSpan span)
        {
            return new LspRange { Start = LspPosition.From(source.GetPosition(span.Start)), End = LspPosition.From(source.GetPosition(span.End)) };
        }
    }
    public sealed class LspDiagnostic
    {
        public LspRange Range { get; set; } = new LspRange();
        public int Severity { get; set; }
        public string Code { get; set; } = "";
        public string Source { get; set; } = "shaderlab-ls";
        public string Message { get; set; } = "";
    }
    public sealed class PublishDiagnosticsParams
    {
        public string Uri { get; set; } = "";
        public int? Version { get; set; }
        public List<LspDiagnostic> Diagnostics { get; set; } = new List<LspDiagnostic>();
    }
    public sealed class DocumentSymbol
    {
        public string Name { get; set; } = "";
        public int Kind { get; set; }
        public LspRange Range { get; set; } = new LspRange();
        public LspRange SelectionRange { get; set; } = new LspRange();
        public List<DocumentSymbol> Children { get; set; } = new List<DocumentSymbol>();
    }
    public sealed class MarkupContent
    {
        public string Kind { get; set; } = "plaintext";
        public string Value { get; set; } = "";
    }
    public sealed class HoverResult
    {
        public MarkupContent Contents { get; set; } = new MarkupContent();
        public LspRange Range { get; set; } = new LspRange();
    }
    public sealed class Location
    {
        public string Uri { get; set; } = "";
        public LspRange Range { get; set; } = new LspRange();
    }
    public sealed class CompletionItem
    {
        public string Label { get; set; } = "";
        public int Kind { get; set; } = 14;
        public string Detail { get; set; } = "";
    }
    public sealed class CompletionList
    {
        public bool IsIncomplete { get; set; }
        public List<CompletionItem> Items { get; set; } = new List<CompletionItem>();
    }
    public sealed class SignatureHelpResult
    {
        public List<SignatureInformation> Signatures { get; set; } = new List<SignatureInformation>();
        public int? ActiveSignature { get; set; }
        public int? ActiveParameter { get; set; }
    }
    public sealed class SignatureInformation
    {
        public string Label { get; set; } = "";
        public string? Documentation { get; set; }
        public List<ParameterInformation> Parameters { get; set; } = new List<ParameterInformation>();
    }
    public sealed class ParameterInformation
    {
        public string Label { get; set; } = "";
    }
    public sealed class DocumentLink
    {
        public LspRange Range { get; set; } = new LspRange();
        public string? Target { get; set; }
        public string? Tooltip { get; set; }
    }
    public sealed class FoldingRange
    {
        public int StartLine { get; set; }
        public int EndLine { get; set; }
        public string? Kind { get; set; }
    }
    public sealed class DocumentHighlight
    {
        public LspRange Range { get; set; } = new LspRange();
        public int Kind { get; set; } = 1; // 1=Text, 2=Read, 3=Write
    }
    public sealed class SemanticTokens
    {
        public List<int> Data { get; set; } = new List<int>();
    }
    public sealed class SymbolInformation
    {
        public string Name { get; set; } = "";
        public int Kind { get; set; }
        public Location Location { get; set; } = new Location();
        public string? ContainerName { get; set; }
    }
    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonSerializable(typeof(PublishDiagnosticsParams))]
    [JsonSerializable(typeof(List<DocumentSymbol>))]
    [JsonSerializable(typeof(HoverResult))]
    [JsonSerializable(typeof(SignatureHelpResult))]
    [JsonSerializable(typeof(List<CompletionItem>))]
    [JsonSerializable(typeof(CompletionList))]
    [JsonSerializable(typeof(List<Location>))]
    [JsonSerializable(typeof(List<DocumentLink>))]
    [JsonSerializable(typeof(List<FoldingRange>))]
    [JsonSerializable(typeof(List<DocumentHighlight>))]
    [JsonSerializable(typeof(SemanticTokens))]
    [JsonSerializable(typeof(List<SymbolInformation>))]
    [JsonSerializable(typeof(ShaderLab.LanguageServer.Analysis.DefinitionStatus))]
    internal partial class LanguageJsonContext : JsonSerializerContext { }
}
