using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShaderLab.LanguageServer.Protocol
{
    public sealed class RpcSuccess
    {
        [JsonPropertyName("jsonrpc")]
        public string JsonRpc { get; set; } = "2.0";
        [JsonPropertyName("id")]
        public JsonElement Id { get; set; }
        [JsonPropertyName("result")]
        public JsonElement Result { get; set; }
    }

    public sealed class RpcFailure
    {
        [JsonPropertyName("jsonrpc")]
        public string JsonRpc { get; set; } = "2.0";
        [JsonPropertyName("id")]
        public JsonElement Id { get; set; }
        [JsonPropertyName("error")]
        public RpcError Error { get; set; } = new RpcError();
    }

    public sealed class RpcNotification
    {
        [JsonPropertyName("jsonrpc")]
        public string JsonRpc { get; set; } = "2.0";
        [JsonPropertyName("method")]
        public string Method { get; set; } = "";
        [JsonPropertyName("params")]
        public JsonElement Parameters { get; set; }
    }

    public sealed class RpcRequest
    {
        [JsonPropertyName("jsonrpc")] public string JsonRpc { get; set; } = "2.0";
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("method")] public string Method { get; set; } = "";
        [JsonPropertyName("params")] public JsonElement Parameters { get; set; }
    }

    public sealed class RpcError
    {
        [JsonPropertyName("code")]
        public int Code { get; set; }
        [JsonPropertyName("message")]
        public string Message { get; set; } = "";
    }

    // Incoming envelopes are validated structurally as JsonElement; typed method parameters
    // will be added here as each LSP method is implemented. No reflection fallback is used.
    [JsonSerializable(typeof(RpcRequest))]
    [JsonSerializable(typeof(RpcNotification))]
    [JsonSerializable(typeof(RpcSuccess))]
    [JsonSerializable(typeof(RpcFailure))]
    internal partial class ProtocolJsonContext : JsonSerializerContext
    {
    }
}
