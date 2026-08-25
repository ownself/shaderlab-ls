using System.Text.Json.Serialization;
using ShaderLab.Protocol.JsonRpc;
using ShaderLab.Protocol.Lsp;

namespace ShaderLab.Protocol.Serialization;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    GenerationMode = JsonSourceGenerationMode.Metadata,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(JsonRpcId))]
[JsonSerializable(typeof(JsonRpcRequestMessage))]
[JsonSerializable(typeof(JsonRpcNotificationMessage))]
[JsonSerializable(typeof(JsonRpcResponseMessage))]
[JsonSerializable(typeof(JsonRpcErrorResponseMessage))]
[JsonSerializable(typeof(JsonRpcError))]
[JsonSerializable(typeof(CancelRequestParams))]
[JsonSerializable(typeof(InitializeParams))]
[JsonSerializable(typeof(InitializedParams))]
[JsonSerializable(typeof(InitializeResult))]
[JsonSerializable(typeof(ServerCapabilities))]
[JsonSerializable(typeof(ServerInfo))]
public partial class ProtocolJsonSerializerContext : JsonSerializerContext
{
}
