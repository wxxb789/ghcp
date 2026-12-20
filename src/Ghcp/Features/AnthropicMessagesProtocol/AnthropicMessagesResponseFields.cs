using System.Text.Json;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsJson;

namespace Ghcp.Features.AnthropicMessagesProtocol;

internal static class AnthropicMessagesResponseFields
{
    public static void WriteText(Utf8JsonWriter writer, ReadOnlySpan<byte> field, ConversationText text)
    {
        writer.WritePropertyName(field);
        text.WriteTo(writer);
    }

    public static string? StopReasonText(ConversationStopReason reason) => reason switch
    {
        ConversationStopReason.None or ConversationStopReason.Unmapped => null,
        ConversationStopReason.EndTurn => "end_turn",
        ConversationStopReason.MaxTokens => "max_tokens",
        ConversationStopReason.StopSequence => "stop_sequence",
        ConversationStopReason.ToolUse => "tool_use",
        ConversationStopReason.ContentFilter or ConversationStopReason.Refusal => "refusal",
        ConversationStopReason.PauseTurn => "pause_turn",
        _ => throw new NotSupportedException($"Unsupported Anthropic message stop reason: {reason}."),
    };

    public static void WriteStop(
        Utf8JsonWriter writer, ConversationStopReason reason, string? reasonText, ConversationText? sequence)
    {
        if (reason != ConversationStopReason.Unmapped)
        {
            writer.WriteString("stop_reason"u8, reasonText);
        }

        if (sequence is { } stop)
        {
            WriteText(writer, "stop_sequence"u8, stop);
        }
        else
        {
            writer.WriteNull("stop_sequence"u8);
        }
    }

    public static void WriteUsage(Utf8JsonWriter writer, ConversationTokenUsage usage, bool atStart = false)
    {
        writer.WriteStartObject("usage"u8);
        writer.WritePropertyName("input_tokens"u8);
        JsJsonWriter.WriteNumber(writer, usage.InputTokens ?? 0);
        writer.WritePropertyName("output_tokens"u8);
        JsJsonWriter.WriteNumber(writer, atStart ? 0 : usage.OutputTokens ?? 0);
        if (usage.CacheReadInputTokensPresent || usage.CacheReadInputTokens is not null)
        {
            writer.WritePropertyName("cache_read_input_tokens"u8);
            if (usage.CacheReadInputTokens is { } cached)
            {
                JsJsonWriter.WriteNumber(writer, cached);
            }
            else
            {
                writer.WriteNullValue();
            }
        }

        if (usage.CacheCreationInputTokens is { } created)
        {
            writer.WritePropertyName("cache_creation_input_tokens"u8);
            JsJsonWriter.WriteNumber(writer, created);
        }

        writer.WriteEndObject();
    }
}
