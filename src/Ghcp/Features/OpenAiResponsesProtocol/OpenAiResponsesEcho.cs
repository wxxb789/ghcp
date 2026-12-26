using System.Text.Json;
using Ghcp.Kernel.Conversation;

namespace Ghcp.Features.OpenAiResponsesProtocol;

/// <summary>
/// The Responses-only request fields echoed in the response envelope. Raw copies of the caller's
/// JSON values live here rather than in Kernel/Conversation.
/// </summary>
public sealed class OpenAiResponsesEcho
{
    public ConversationText? Instructions { get; init; }

    public byte[]? PreviousResponseId { get; init; }

    public byte[]? Conversation { get; init; }

    public byte[]? Metadata { get; init; }

    public byte[]? ToolChoice { get; init; }

    public byte[]? Tools { get; init; }

    public byte[]? TopP { get; init; }

    public byte[]? Temperature { get; init; }

    public byte[]? Truncation { get; init; }

    public byte[]? Store { get; init; }

    public byte[]? User { get; init; }

    public byte[]? ServiceTier { get; init; }

    public bool? ParallelToolCalls { get; init; }

    public void Write(Utf8JsonWriter writer)
    {
        WriteRaw(writer, "previous_response_id", PreviousResponseId, "null"u8);
        WriteRaw(writer, "conversation", Conversation, "null"u8);
        if (Instructions is { } instructions)
        {
            writer.WritePropertyName("instructions");
            instructions.WriteTo(writer);
        }
        else
        {
            writer.WriteNull("instructions");
        }

        WriteRaw(writer, "metadata", Metadata, "null"u8);
        writer.WriteBoolean("parallel_tool_calls", ParallelToolCalls ?? true);
        WriteRaw(writer, "temperature", Temperature, "null"u8);
        WriteRaw(writer, "tool_choice", ToolChoice, "\"auto\""u8);
        WriteRaw(writer, "tools", Tools, "[]"u8);
        WriteRaw(writer, "top_p", TopP, "null"u8);
        WriteRaw(writer, "truncation", Truncation, "null"u8);
        WriteRaw(writer, "store", Store, "null"u8);
        WriteRaw(writer, "user", User, "null"u8);
        WriteRaw(writer, "service_tier", ServiceTier, "null"u8);
    }

    private static void WriteRaw(Utf8JsonWriter writer, string property, byte[]? value, ReadOnlySpan<byte> fallback)
    {
        writer.WritePropertyName(property);
        if (value is null)
        {
            writer.WriteRawValue(fallback, skipInputValidation: true);
            return;
        }

        using JsonDocument document = JsonDocument.Parse(value);
        document.RootElement.WriteTo(writer);
    }
}
