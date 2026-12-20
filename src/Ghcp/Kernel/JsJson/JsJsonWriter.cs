using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;

namespace Ghcp.Kernel.JsJson;

/// <summary>Serialize parsed JSON with ECMAScript key ordering, number spelling and string escaping.</summary>
public static class JsJsonWriter
{
    public static string Stringify(ReadOnlySpan<byte> json) => Encoding.UTF8.GetString(Build(json).WrittenSpan);

    public static byte[] Canonicalize(ReadOnlySpan<byte> json) => Build(json).WrittenSpan.ToArray();

    public static byte[] Canonicalize(string json) => Canonicalize(JsJsonString.EncodeJsonInput(json).AsSpan());

    public static void WriteValue(Utf8JsonWriter writer, ReadOnlySpan<byte> json) =>
        writer.WriteRawValue(Build(json).WrittenSpan, skipInputValidation: true);

    public static void WriteNumber(Utf8JsonWriter writer, double value)
    {
        if (!double.IsFinite(value))
        {
            writer.WriteNullValue();
            return;
        }

        Span<byte> text = stackalloc byte[JsNumberText.MaximumLength];
        writer.WriteRawValue(text[..JsNumberText.WriteFinite(value, text)], skipInputValidation: true);
    }

    public static void WriteString(Utf8JsonWriter writer, string value)
    {
        int length = JsJsonString.QuotedLength(value);
        byte[]? rented = null;
        Span<byte> quote = length <= 512 ? stackalloc byte[length] : (rented = ArrayPool<byte>.Shared.Rent(length)).AsSpan(0, length);
        try
        {
            JsJsonString.WriteQuoted(value, quote);
            writer.WriteRawValue(quote, skipInputValidation: true);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented, clearArray: true);
            }
        }
    }

    internal static void WriteScalar(IBufferWriter<byte> output, JsonTokenType kind, ReadOnlySpan<byte> raw)
    {
        switch (kind)
        {
            case JsonTokenType.String:
                if (!raw[1..^1].Contains((byte)'\\'))
                {
                    output.Write(raw);
                }
                else
                {
                    var reader = new Utf8JsonReader(raw);
                    reader.Read();
                    WriteString(output, JsJsonString.Decode(ref reader));
                }

                break;
            case JsonTokenType.Number:
                var numberReader = new Utf8JsonReader(raw);
                numberReader.Read();
                double value = numberReader.GetDouble();
                if (double.IsFinite(value))
                {
                    Span<byte> number = output.GetSpan(JsNumberText.MaximumLength);
                    output.Advance(JsNumberText.WriteFinite(value, number));
                }
                else
                {
                    output.Write("null"u8);
                }

                break;
            default:
                output.Write(raw);
                break;
        }
    }

    internal static void WriteString(IBufferWriter<byte> output, string value)
    {
        int length = JsJsonString.QuotedLength(value);
        JsJsonString.WriteQuoted(value, output.GetSpan(length));
        output.Advance(length);
    }

    private static ArrayBufferWriter<byte> Build(ReadOnlySpan<byte> json)
    {
        if (!Utf8.IsValid(json))
        {
            throw new JsonException("Invalid UTF-8 in JSON value.");
        }

        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 1024 });
        if (!reader.Read())
        {
            throw new JsonException("Expected a JSON value.");
        }

        var output = new ArrayBufferWriter<byte>(Math.Clamp(json.Length, 16, 4096));
        if (reader.TokenType is JsonTokenType.StartArray or JsonTokenType.StartObject)
        {
            var tree = new JsJsonTree(json);
            tree.Write(ref reader, output);
        }
        else
        {
            WriteScalar(output, reader.TokenType, json[(int)reader.TokenStartIndex..(int)reader.BytesConsumed]);
        }

        // Validate that there is no second value or trailing non-JSON data.
        reader.Read();
        return output;
    }
}
