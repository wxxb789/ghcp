using System.Buffers;
using System.Text.Json;

namespace Ghcp.Features.M365Target;

/// <summary>Builds the small JSON values a normalized catalog model carries as raw elements.</summary>
internal static class M365CatalogValue
{
    private static readonly JsonElement TrueValue = Parse("true");
    private static readonly JsonElement FalseValue = Parse("false");

    internal static JsonElement String(string value)
    {
        var buffer = new ArrayBufferWriter<byte>(value.Length + 2);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStringValue(value);
        }

        using JsonDocument document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    internal static JsonElement Number(long value)
    {
        var buffer = new ArrayBufferWriter<byte>(20);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteNumberValue(value);
        }

        using JsonDocument document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    internal static JsonElement Bool(bool value) => value ? TrueValue : FalseValue;

    private static JsonElement Parse(string literal)
    {
        using JsonDocument document = JsonDocument.Parse(literal);
        return document.RootElement.Clone();
    }
}
