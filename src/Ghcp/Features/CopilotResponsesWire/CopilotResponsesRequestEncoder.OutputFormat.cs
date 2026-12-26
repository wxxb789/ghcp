using System.Text.Json;
using Ghcp.Kernel.Conversation;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>The structured-output cell: `output_config.format` becomes `text.format`.</summary>
public static partial class CopilotResponsesRequestEncoder
{
    private static void WriteTextFormat(Utf8JsonWriter writer, ConversationOutputFormat? format)
    {
        if (format is ConversationOutputFormat.JsonObjectFormat)
        {
            writer.WriteStartObject("text");
            writer.WriteStartObject("format");
            writer.WriteString("type", "json_object");
            writer.WriteEndObject();
            writer.WriteEndObject();
            return;
        }

        if (format is not ConversationOutputFormat.JsonSchemaFormat schema)
        {
            return;
        }

        writer.WriteStartObject("text");
        writer.WriteStartObject("format");
        writer.WriteString("type", "json_schema");
        if (schema.Name is { } name)
        {
            WriteText(writer, "name", name);
        }
        else
        {
            writer.WriteString("name", DefaultOutputName);
        }

        writer.WritePropertyName("schema");
        schema.Schema.WriteTo(writer);
        if (schema.Description is { } description)
        {
            WriteText(writer, "description", description);
        }

        if (schema.Strict is { } strict)
        {
            writer.WriteBoolean("strict", strict);
        }

        writer.WriteEndObject();
        writer.WriteEndObject();
    }
}
