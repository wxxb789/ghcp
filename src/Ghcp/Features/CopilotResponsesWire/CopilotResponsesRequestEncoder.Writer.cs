using System.Text.Json;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsJson;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// The field writers the translated encoder shares: every optional field is written explicitly with
/// JSON `null` when the reference writes it, because the absence and the null are different bodies.
/// </summary>
public static partial class CopilotResponsesRequestEncoder
{
    private static void WriteNullableString(Utf8JsonWriter writer, string field, string? value)
    {
        writer.WritePropertyName(field);
        if (value is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            JsJsonWriter.WriteString(writer, value);
        }
    }

    private static void WriteNumberOrNull(Utf8JsonWriter writer, string field, double? value)
    {
        writer.WritePropertyName(field);
        if (value is { } number)
        {
            JsJsonWriter.WriteNumber(writer, number);
        }
        else
        {
            writer.WriteNullValue();
        }
    }

    private static void WriteText(Utf8JsonWriter writer, string field, ConversationText text)
    {
        writer.WritePropertyName(field);
        text.WriteTo(writer);
    }
}
