using System.Text.Json;

namespace Ghcp.Features.OpenAiResponsesProtocol;

public sealed partial class OpenAiResponsesStreamEncoder
{
    private static void WriteMessageItem(Utf8JsonWriter writer, MessageState message, string status)
    {
        writer.WriteStartObject();
        writer.WriteString("id", message.Id);
        writer.WriteString("type", "message");
        writer.WriteString("role", "assistant");
        writer.WriteString("status", status);
        writer.WriteStartArray("content");
        foreach (MessagePartState part in message.Parts)
        {
            if (part.Refusal)
            {
                writer.WriteStartObject();
                writer.WriteString("type", "refusal");
                writer.WriteString("refusal", part.TextValue);
                writer.WriteEndObject();
            }
            else
            {
                writer.WriteStartObject();
                writer.WriteString("type", "output_text");
                writer.WriteString("text", part.TextValue);
                writer.WriteStartArray("annotations");
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
        }

        writer.WriteEndArray();
        if (!string.IsNullOrEmpty(message.Phase))
        {
            writer.WriteString("phase", message.Phase);
        }

        writer.WriteEndObject();
    }

    private static void WriteEmptyPart(Utf8JsonWriter writer, bool refusal)
    {
        writer.WriteStartObject();
        if (refusal)
        {
            writer.WriteString("type", "refusal");
            writer.WriteString("refusal", string.Empty);
        }
        else
        {
            writer.WriteString("type", "output_text");
            writer.WriteString("text", string.Empty);
            writer.WriteStartArray("annotations");
            writer.WriteEndArray();
        }

        writer.WriteEndObject();
    }

    private static void WriteTextPart(Utf8JsonWriter writer, string text)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "output_text");
        writer.WriteString("text", text);
        writer.WriteStartArray("annotations");
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteRefusalPart(Utf8JsonWriter writer, string text)
    {
        writer.WriteStartObject();
        writer.WriteString("type", "refusal");
        writer.WriteString("refusal", text);
        writer.WriteEndObject();
    }
}
