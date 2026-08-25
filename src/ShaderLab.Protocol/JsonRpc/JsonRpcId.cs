using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShaderLab.Protocol.JsonRpc;

[JsonConverter(typeof(JsonRpcIdJsonConverter))]
public readonly struct JsonRpcId : IEquatable<JsonRpcId>
{
    private readonly long _number;
    private readonly string? _text;

    public JsonRpcId(long number)
    {
        Kind = JsonRpcIdKind.Number;
        _number = number;
        _text = null;
    }

    public JsonRpcId(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Kind = JsonRpcIdKind.Text;
        _text = text;
        _number = default;
    }

    public JsonRpcIdKind Kind { get; }

    public long Number => Kind == JsonRpcIdKind.Number
        ? _number
        : throw new InvalidOperationException("The JSON-RPC id is not numeric.");

    public string Text => Kind == JsonRpcIdKind.Text
        ? _text!
        : throw new InvalidOperationException("The JSON-RPC id is not a string.");

    public static bool TryRead(JsonElement element, out JsonRpcId id)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out long number))
        {
            id = new JsonRpcId(number);
            return true;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            string? text = element.GetString();
            if (text is not null)
            {
                id = new JsonRpcId(text);
                return true;
            }
        }

        id = default;
        return false;
    }

    public bool Equals(JsonRpcId other)
    {
        return Kind == other.Kind && Kind switch
        {
            JsonRpcIdKind.Number => _number == other._number,
            JsonRpcIdKind.Text => string.Equals(_text, other._text, StringComparison.Ordinal),
            _ => true,
        };
    }

    public override bool Equals(object? obj)
    {
        return obj is JsonRpcId other && Equals(other);
    }

    public override int GetHashCode()
    {
        return Kind switch
        {
            JsonRpcIdKind.Number => HashCode.Combine(Kind, _number),
            JsonRpcIdKind.Text => HashCode.Combine(Kind, _text),
            _ => 0,
        };
    }

    public override string ToString()
    {
        return Kind == JsonRpcIdKind.Number
            ? _number.ToString(CultureInfo.InvariantCulture)
            : _text ?? string.Empty;
    }

    public static bool operator ==(JsonRpcId left, JsonRpcId right)
    {
        return left.Equals(right);
    }

    public static bool operator !=(JsonRpcId left, JsonRpcId right)
    {
        return !left.Equals(right);
    }
}

public enum JsonRpcIdKind
{
    None,
    Number,
    Text,
}

public sealed class JsonRpcIdJsonConverter : JsonConverter<JsonRpcId>
{
    public override JsonRpcId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out long number))
        {
            return new JsonRpcId(number);
        }

        if (reader.TokenType == JsonTokenType.String)
        {
            return new JsonRpcId(reader.GetString()!);
        }

        throw new JsonException("A JSON-RPC id must be an integer or a string.");
    }

    public override void Write(Utf8JsonWriter writer, JsonRpcId value, JsonSerializerOptions options)
    {
        switch (value.Kind)
        {
            case JsonRpcIdKind.Number:
                writer.WriteNumberValue(value.Number);
                break;
            case JsonRpcIdKind.Text:
                writer.WriteStringValue(value.Text);
                break;
            default:
                writer.WriteNullValue();
                break;
        }
    }
}
