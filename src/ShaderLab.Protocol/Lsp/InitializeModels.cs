using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShaderLab.Protocol.Lsp;

public sealed class InitializeParams
{
    [JsonPropertyName("capabilities")]
    public required JsonElement Capabilities { get; init; }
}

public sealed class InitializedParams
{
}

public sealed class InitializeResult
{
    [JsonPropertyName("capabilities")]
    public required ServerCapabilities Capabilities { get; init; }

    [JsonPropertyName("serverInfo")]
    public required ServerInfo ServerInfo { get; init; }
}

public sealed class ServerCapabilities
{
    [JsonPropertyName("textDocumentSync")]
    public int TextDocumentSync { get; init; }
}

public sealed class ServerInfo
{
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("version")]
    public required string Version { get; init; }
}
