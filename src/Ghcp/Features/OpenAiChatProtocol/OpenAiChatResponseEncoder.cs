using System.Buffers;
using System.Text.Json;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsJson;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.OpenAiChatProtocol;

/// <summary>Encodes canonical IR responses as OpenAI Chat Completions JSON.</summary>
public static class OpenAiChatResponseEncoder
{
    public const string FailedFinishMessage = "Upstream Responses returned an error finish reason.";

    public static byte[] Encode(
        ConversationResponse response,
        OpenAiChatResponseContext context,
        string? modelOverride = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(context);

        string finishReason = MapFinishReason(response.StopReason, streaming: false);
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("id");
            response.Id.WriteTo(writer);
            writer.WriteString("object", "chat.completion");
            writer.WriteNumber("created", response.Created ?? (timeProvider ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds());
            writer.WritePropertyName("model");
            (modelOverride is null ? response.ServedModel : ConversationText.FromOwned(modelOverride)).WriteTo(writer);
            writer.WriteStartArray("choices");
            writer.WriteStartObject();
            writer.WriteNumber("index", 0);
            writer.WriteString("finish_reason", finishReason);
            WriteMessage(writer, response.Output);
            writer.WriteEndObject();
            writer.WriteEndArray();
            if (HasUsage(response.Usage))
            {
                WriteUsage(writer, response.Usage);
            }

            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    internal static string MapFinishReason(ConversationStopReason reason, bool streaming)
    {
        return reason switch
        {
            ConversationStopReason.EndTurn => "stop",
            ConversationStopReason.MaxTokens => "length",
            ConversationStopReason.ToolUse => "tool_calls",
            ConversationStopReason.ContentFilter => "content_filter",
            ConversationStopReason.Refusal => "stop",
            ConversationStopReason.StopSequence => "stop",
            ConversationStopReason.Incomplete => "stop",
            ConversationStopReason.None => "stop",
            ConversationStopReason.Unmapped when streaming => "stop",
            ConversationStopReason.Unmapped => "stop",
            ConversationStopReason.Failed when streaming => "stop",
            ConversationStopReason.Failed => throw FailedFinish(),
            _ => "stop",
        };
    }

    internal static ProxyErrorException FailedFinish() =>
        new(new ProxyError(
            ProxyErrorKind.TranslationFailure,
            502,
            FailedFinishMessage,
            Code: "upstream_responses_error"));

    private static void WriteMessage(Utf8JsonWriter writer, ConversationPart[] output)
    {
        string? text = null;
        string? reasoning = null;
        string? refusal = null;
        bool hasText = false;
        bool hasRefusal = false;
        var toolCalls = new List<ConversationPart.ToolCallPart>();
        foreach (ConversationPart part in output)
        {
            switch (part)
            {
                case ConversationPart.TextPart textPart:
                    hasText = true;
                    text = (text ?? string.Empty) + textPart.Text.Decode();
                    break;
                case ConversationPart.ReasoningPart { SummaryText: { IsEmpty: false } summary }:
                    reasoning = (reasoning ?? string.Empty) + summary.Decode();
                    break;
                case ConversationPart.RefusalPart refusalPart:
                    hasRefusal = true;
                    refusal = (refusal ?? string.Empty) + refusalPart.Text.Decode();
                    break;
                case ConversationPart.ToolCallPart call:
                    toolCalls.Add(call);
                    break;
            }
        }

        writer.WriteStartObject("message");
        writer.WriteString("role", "assistant");
        if (hasText)
        {
            writer.WriteString("content", text ?? string.Empty);
        }
        else if (hasRefusal || toolCalls.Count > 0)
        {
            writer.WriteNull("content");
        }

        if (reasoning is not null)
        {
            writer.WriteString("reasoning_text", reasoning);
        }

        if (toolCalls.Count > 0)
        {
            writer.WriteStartArray("tool_calls");
            foreach (ConversationPart.ToolCallPart call in toolCalls)
            {
                writer.WriteStartObject();
                writer.WritePropertyName("id");
                call.CallId.WriteTo(writer);
                writer.WriteString("type", "function");
                writer.WriteStartObject("function");
                writer.WritePropertyName("name");
                call.Name.WriteTo(writer);
                writer.WriteString("arguments", ArgumentsOf(call));
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        if (hasRefusal)
        {
            writer.WriteString("refusal", refusal ?? string.Empty);
        }

        writer.WriteEndObject();
    }

    internal static string ArgumentsOf(ConversationPart.ToolCallPart call) =>
        call.ArgumentsText is { } argumentsText
            ? argumentsText.Decode()
            : (call.ArgumentsJson.IsEmpty ? "{}" : JsJsonWriter.Stringify(call.ArgumentsJson.Span));

    internal static bool HasUsage(ConversationTokenUsage usage) =>
        usage.InputTokens is not null
        || usage.OutputTokens is not null
        || usage.TotalTokens is not null
        || usage.CacheReadInputTokens is not null
        || usage.ReasoningTokens is not null;

    internal static void WriteUsage(Utf8JsonWriter writer, ConversationTokenUsage usage)
    {
        writer.WriteStartObject("usage");
        if (usage.InputTokens is { } input)
        {
            WriteNumber(writer, "prompt_tokens", input);
        }

        if (usage.OutputTokens is { } output)
        {
            WriteNumber(writer, "completion_tokens", output);
        }

        if (usage.TotalTokens is { } total)
        {
            WriteNumber(writer, "total_tokens", total);
        }
        else if (usage.InputTokens is not null || usage.OutputTokens is not null)
        {
            WriteNumber(writer, "total_tokens", (usage.InputTokens ?? 0) + (usage.OutputTokens ?? 0));
        }

        if (usage.CacheReadInputTokens is { } cached)
        {
            writer.WriteStartObject("prompt_tokens_details");
            WriteNumber(writer, "cached_tokens", cached);
            writer.WriteEndObject();
        }

        if (usage.ReasoningTokens is { } reasoning)
        {
            writer.WriteStartObject("completion_tokens_details");
            WriteNumber(writer, "reasoning_tokens", reasoning);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    private static void WriteNumber(Utf8JsonWriter writer, string property, double value)
    {
        writer.WritePropertyName(property);
        JsJsonWriter.WriteNumber(writer, value);
    }
}
