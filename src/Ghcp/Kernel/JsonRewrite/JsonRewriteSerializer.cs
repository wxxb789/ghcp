using System.Buffers;
using System.Text.Json;

namespace Ghcp.Kernel.JsonRewrite;

internal static class JsonRewriteSerializer
{
    private static readonly JsonWriterOptions Options = new()
    {
        Indented = false,
    };

    public static byte[] Serialize(JsonRewriteNode root)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer, Options))
        {
            WriteNode(writer, root);
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Write one node into a caller's writer, without the intermediate buffer copy.</summary>
    internal static void Write(Utf8JsonWriter writer, JsonRewriteNode root) => WriteNode(writer, root);

    private static void WriteNode(Utf8JsonWriter writer, JsonRewriteNode node)
    {
        if (!node.Modified)
        {
            writer.WriteRawValue(node.RawSpan().Span, skipInputValidation: true);
            return;
        }

        switch (node.Kind)
        {
            case JsonRewriteNodeKind.ObjectValue:
                if (node.Properties!.Exists(static property => !property.EscapedName.IsEmpty))
                {
                    WriteObjectWithEscapedNames(writer, node.Properties);
                    break;
                }

                writer.WriteStartObject();
                foreach (JsonRewriteProperty property in node.Properties!)
                {
                    writer.WritePropertyName(property.Name);
                    WriteNode(writer, property.Value);
                }

                writer.WriteEndObject();
                break;
            case JsonRewriteNodeKind.Array:
                writer.WriteStartArray();
                foreach (JsonRewriteNode element in node.Elements!)
                {
                    WriteNode(writer, element);
                }

                writer.WriteEndArray();
                break;
            default:
                writer.WriteRawValue(node.RawSpan().Span, skipInputValidation: true);
                break;
        }
    }

    private static void WriteObjectWithEscapedNames(Utf8JsonWriter writer, List<JsonRewriteProperty> properties)
    {
        // WritePropertyName would replace an unpaired code unit; emit the already quoted token instead.
        var buffer = new ArrayBufferWriter<byte>();
        buffer.Write("{"u8);
        for (int index = 0; index < properties.Count; index++)
        {
            JsonRewriteProperty property = properties[index];
            if (index != 0)
            {
                buffer.Write(","u8);
            }

            buffer.Write(property.EscapedName.IsEmpty ? JsonWireString.Encode(property.Name) : property.EscapedName.Span);
            buffer.Write(":"u8);
            buffer.Write(property.Value.Modified ? Serialize(property.Value) : property.Value.RawSpan().Span);
        }

        buffer.Write("}"u8);
        writer.WriteRawValue(buffer.WrittenSpan, skipInputValidation: true);
    }
}
