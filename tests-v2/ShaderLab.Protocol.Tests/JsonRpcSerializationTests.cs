using System.Text;
using System.Text.Json;
using ShaderLab.Protocol.JsonRpc;
using ShaderLab.Protocol.Serialization;

namespace ShaderLab.Protocol.Tests;

public sealed class JsonRpcSerializationTests
{
    [Fact]
    public void ParserAcceptsNumberAndStringIds()
    {
        JsonRpcInboundMessage numeric = JsonRpcInboundMessage.Parse(
            Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"id\":42,\"method\":\"test\"}"));
        JsonRpcInboundMessage text = JsonRpcInboundMessage.Parse(
            Encoding.UTF8.GetBytes("{\"jsonrpc\":\"2.0\",\"id\":\"request-1\",\"method\":\"test\"}"));

        Assert.Equal(new JsonRpcId(42), numeric.Id);
        Assert.Equal(new JsonRpcId("request-1"), text.Id);
    }

    [Fact]
    public void ParserClonesParametersFromTheInputDocument()
    {
        JsonRpcInboundMessage message = JsonRpcInboundMessage.Parse(
            Encoding.UTF8.GetBytes(
                "{\"jsonrpc\":\"2.0\",\"method\":\"test\",\"params\":{\"value\":7}}"));

        Assert.False(message.IsRequest);
        Assert.Equal(7, message.Params!.Value.GetProperty("value").GetInt32());
    }

    [Fact]
    public void SourceGeneratedContextRoundTripsEnvelopeDtosAndIdUnion()
    {
        using JsonDocument resultDocument = JsonDocument.Parse("{\"ok\":true}");
        JsonRpcResponseMessage original = new()
        {
            Id = new JsonRpcId("abc"),
            Result = resultDocument.RootElement.Clone(),
        };

        byte[] json = JsonSerializer.SerializeToUtf8Bytes(
            original,
            ProtocolJsonSerializerContext.Default.JsonRpcResponseMessage);
        JsonRpcResponseMessage? roundTrip = JsonSerializer.Deserialize(
            json,
            ProtocolJsonSerializerContext.Default.JsonRpcResponseMessage);

        Assert.NotNull(roundTrip);
        Assert.Equal(original.Id, roundTrip.Id);
        Assert.True(roundTrip.Result!.Value.GetProperty("ok").GetBoolean());

    }

    [Fact]
    public void ErrorSerializerWritesNullIdForUnidentifiedMessages()
    {
        byte[] json = ProtocolJsonSerializer.SerializeError(
            null,
            JsonRpcErrorCodes.ParseError,
            "Parse error.");
        using JsonDocument document = JsonDocument.Parse(json);

        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("id").ValueKind);
        Assert.Equal(
            JsonRpcErrorCodes.ParseError,
            document.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }
}
