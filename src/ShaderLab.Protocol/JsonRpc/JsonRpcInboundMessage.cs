using System.Text.Json;

namespace ShaderLab.Protocol.JsonRpc;

public sealed class JsonRpcInboundMessage
{
    private JsonRpcInboundMessage(JsonRpcId? id, string method, JsonElement? parameters)
    {
        Id = id;
        Method = method;
        Params = parameters;
    }

    public JsonRpcId? Id { get; }

    public string Method { get; }

    public JsonElement? Params { get; }

    public bool IsRequest => Id.HasValue;

    public static JsonRpcInboundMessage Parse(ReadOnlyMemory<byte> payload)
    {
        using JsonDocument document = JsonDocument.Parse(payload);
        JsonElement root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("jsonrpc", out JsonElement version) ||
            version.ValueKind != JsonValueKind.String ||
            !string.Equals(version.GetString(), "2.0", StringComparison.Ordinal) ||
            !root.TryGetProperty("method", out JsonElement methodElement) ||
            methodElement.ValueKind != JsonValueKind.String)
        {
            throw new JsonRpcMessageException(JsonRpcErrorCodes.InvalidRequest, "Invalid JSON-RPC request.");
        }

        string? method = methodElement.GetString();
        if (string.IsNullOrEmpty(method))
        {
            throw new JsonRpcMessageException(JsonRpcErrorCodes.InvalidRequest, "The JSON-RPC method is required.");
        }

        JsonElement? parameters = null;
        if (root.TryGetProperty("params", out JsonElement paramsElement))
        {
            if (paramsElement.ValueKind is not JsonValueKind.Object and not JsonValueKind.Array)
            {
                throw new JsonRpcMessageException(JsonRpcErrorCodes.InvalidParams, "JSON-RPC params must be an object or array.");
            }

            parameters = paramsElement.Clone();
        }

        JsonRpcId? id = null;
        if (root.TryGetProperty("id", out JsonElement idElement))
        {
            if (!JsonRpcId.TryRead(idElement, out JsonRpcId parsedId))
            {
                throw new JsonRpcMessageException(JsonRpcErrorCodes.InvalidRequest, "A JSON-RPC id must be an integer or a string.");
            }

            id = parsedId;
        }

        return new JsonRpcInboundMessage(id, method, parameters);
    }
}

public sealed class JsonRpcMessageException : Exception
{
    public JsonRpcMessageException(int code, string message)
        : base(message)
    {
        Code = code;
    }

    public int Code { get; }
}

public sealed class JsonRpcHandlerException : Exception
{
    public JsonRpcHandlerException(int code, string message, JsonElement? data = null)
        : base(message)
    {
        Code = code;
        ErrorData = data;
    }

    public int Code { get; }

    public JsonElement? ErrorData { get; }
}
