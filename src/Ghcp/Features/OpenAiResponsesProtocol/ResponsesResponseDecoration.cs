using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ghcp.Features.OpenAiResponsesProtocol;

/// <summary>
/// The emulator decoration applied to every Responses response object (non-stream body and each
/// streamed frame carrying an object <c>response</c>): served model plus the six stored-state echo fields.
/// </summary>
public sealed record ResponsesResponseDecoration(
    string Model,
    string? PreviousResponseId,
    JsonObject Conversation,
    JsonNode? Truncation,
    bool Store,
    string? User,
    string? ServiceTier)
{
    public JsonObject Decorate(JsonObject upstreamResponse)
    {
        ArgumentNullException.ThrowIfNull(upstreamResponse);
        var decorated = (JsonObject)upstreamResponse.DeepClone();
        decorated["model"] = JsonValue.Create(Model);
        SetNullableString(decorated, "previous_response_id", PreviousResponseId);
        decorated["conversation"] = Conversation.DeepClone();
        decorated["truncation"] = Truncation?.DeepClone();
        decorated["store"] = JsonValue.Create(Store);
        SetNullableString(decorated, "user", User);
        SetNullableString(decorated, "service_tier", ServiceTier);
        return decorated;
    }

    public void WriteFields(Utf8JsonWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        WriteNullableString(writer, "previous_response_id", PreviousResponseId);
        writer.WritePropertyName("conversation");
        Conversation.WriteTo(writer);
        writer.WritePropertyName("truncation");
        if (Truncation is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            Truncation.WriteTo(writer);
        }

        writer.WriteBoolean("store", Store);
        WriteNullableString(writer, "user", User);
        WriteNullableString(writer, "service_tier", ServiceTier);
    }

    private static void SetNullableString(JsonObject target, string property, string? value)
    {
        target[property] = value is null ? null : JsonValue.Create(value);
    }

    private static void WriteNullableString(Utf8JsonWriter writer, string property, string? value)
    {
        writer.WritePropertyName(property);
        if (value is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            writer.WriteStringValue(value);
        }
    }
}
