using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ShaderLab.Protocol.JsonRpc;

namespace ShaderLab.Protocol.Serialization;

public static class ProtocolJsonSerializer
{
    public static JsonElement ToElement<T>(T value, JsonTypeInfo<T> typeInfo)
    {
        return JsonSerializer.SerializeToElement(value, typeInfo);
    }

    public static byte[] SerializeResponse(JsonRpcId id, JsonElement? result)
    {
        JsonRpcResponseMessage response = new()
        {
            Id = id,
            Result = result,
        };
        return JsonSerializer.SerializeToUtf8Bytes(
            response,
            ProtocolJsonSerializerContext.Default.JsonRpcResponseMessage);
    }

    public static byte[] SerializeError(
        JsonRpcId? id,
        int code,
        string message,
        JsonElement? data = null)
    {
        JsonRpcErrorResponseMessage response = new()
        {
            Id = id,
            Error = new JsonRpcError
            {
                Code = code,
                Message = message,
                Data = data,
            },
        };
        return JsonSerializer.SerializeToUtf8Bytes(
            response,
            ProtocolJsonSerializerContext.Default.JsonRpcErrorResponseMessage);
    }
}
