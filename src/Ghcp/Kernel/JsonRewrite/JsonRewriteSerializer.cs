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
                if (node.OwnedText is not null)
                {
                    writer.WriteStringValue(node.OwnedText);
                }
                else
                {
                    writer.WriteRawValue(node.RawSpan().Span, skipInputValidation: true);
                }

                break;
        }
    }
}
