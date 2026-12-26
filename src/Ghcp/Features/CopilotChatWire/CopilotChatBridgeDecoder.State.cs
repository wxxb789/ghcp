using System.Text.Json;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.CopilotChatWire;

public static partial class CopilotChatBridgeDecoder
{
    internal sealed partial class BridgeState
    {
        public static (ConversationStopReason Stop, string? ErrorMessage, string? ErrorKind) MapFinish(string reason) =>
            reason switch
            {
                "stop" => (ConversationStopReason.EndTurn, null, null),
                "tool_calls" => (ConversationStopReason.ToolUse, null, null),
                "length" => (ConversationStopReason.MaxTokens, null, null),
                "content_filter" => (ConversationStopReason.ContentFilter, null, null),
                "error" => (ConversationStopReason.Failed,
                    "Upstream Chat Completions returned an error finish reason.", "upstream_chat_error"),
                _ => (ConversationStopReason.Unmapped,
                    "Upstream Chat Completions returned an unsupported finish reason.", "unknown_finish_reason"),
            };

        private static bool Own(JsonRewriteNode node, string property) =>
            node.Kind == JsonRewriteNodeKind.ObjectValue && node.FindPropertyEntry(property) is not null;

        private static string? StringValue(JsonRewriteNode? node) =>
            node is { Kind: JsonRewriteNodeKind.StringValue } && node.TryGetString(out string? text) ? text : null;

        private static string? ReadOptionalString(JsonRewriteNode record, string key)
        {
            if (!Own(record, key))
            {
                return null;
            }

            JsonRewriteNode value = record.FindProperty(key)!;
            if (value.Kind == JsonRewriteNodeKind.Null)
            {
                return null;
            }

            string? text = value.Kind == JsonRewriteNodeKind.StringValue ? StringValue(value) : null;
            if (string.IsNullOrEmpty(text))
            {
                throw Invalid($"Upstream Chat Completions field \"{key}\" is invalid.", $"invalid_{key}");
            }

            return text;
        }

        private static string? ReadUpstreamError(JsonRewriteNode chunk)
        {
            string? type = StringValue(chunk.FindProperty("type"));
            if (type == "error")
            {
                JsonRewriteNode? error = chunk.FindProperty("error");
                if (error is { Kind: JsonRewriteNodeKind.ObjectValue } && error.FindProperty("message") is { } messageNode
                    && messageNode.Kind == JsonRewriteNodeKind.StringValue)
                {
                    return Sanitize(StringValue(messageNode) ?? string.Empty);
                }

                if (chunk.FindProperty("message") is { Kind: JsonRewriteNodeKind.StringValue } chunkMessage)
                {
                    return Sanitize(StringValue(chunkMessage) ?? string.Empty);
                }

                return "Upstream Chat Completions returned an error frame.";
            }

            if (!Own(chunk, "error"))
            {
                return null;
            }

            JsonRewriteNode? errorValue = chunk.FindProperty("error");
            if (errorValue is { Kind: JsonRewriteNodeKind.ObjectValue } && errorValue.FindProperty("message") is { } msg
                && msg.Kind == JsonRewriteNodeKind.StringValue)
            {
                return Sanitize(StringValue(msg) ?? string.Empty);
            }

            return "Upstream Chat Completions returned an error frame.";
        }

        private static string Sanitize(string value)
        {
            string message = SubagentMarkerText.TrimStartJs(SubagentMarkerText.TrimEndJs(value));
            if (message.Length == 0 || message.Length > 240
                || message.Contains('{') || message.Contains('}') || message.Contains('[') || message.Contains(']'))
            {
                return "Upstream Chat Completions returned an error frame.";
            }

            return message;
        }

        private static ConversationTokenUsage? ParseUsage(JsonRewriteNode? value)
        {
            if (value is null || value.Kind == JsonRewriteNodeKind.Null)
            {
                return null;
            }

            if (value.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                throw Invalid("Upstream Chat Completions usage is invalid.", "invalid_upstream_usage");
            }

            double? prompt = ReadNullableFiniteNumber(value, "prompt_tokens");
            double? completion = ReadNullableFiniteNumber(value, "completion_tokens");
            double? total = ReadNullableFiniteNumber(value, "total_tokens");
            double? cached = null;
            JsonRewriteNode? promptDetails = value.FindProperty("prompt_tokens_details");
            if (promptDetails is not null && promptDetails.Kind != JsonRewriteNodeKind.Null)
            {
                if (promptDetails.Kind != JsonRewriteNodeKind.ObjectValue)
                {
                    throw Invalid("Upstream Chat Completions prompt token details are invalid.", "invalid_upstream_usage");
                }

                cached = ReadNullableFiniteNumber(promptDetails, "cached_tokens");
            }

            double? reasoning = null;
            JsonRewriteNode? completionDetails = value.FindProperty("completion_tokens_details");
            if (completionDetails is not null && completionDetails.Kind != JsonRewriteNodeKind.Null)
            {
                if (completionDetails.Kind != JsonRewriteNodeKind.ObjectValue)
                {
                    throw Invalid("Upstream Chat Completions completion token details are invalid.", "invalid_upstream_usage");
                }

                reasoning = ReadNullableFiniteNumber(completionDetails, "reasoning_tokens");
            }

            if (prompt is null || total is null)
            {
                return null;
            }

            return new ConversationTokenUsage(
                InputTokens: prompt,
                OutputTokens: completion,
                CacheReadInputTokens: cached,
                ReasoningTokens: reasoning,
                TotalTokens: total);
        }

        private static double? ReadNullableFiniteNumber(JsonRewriteNode record, string key)
        {
            if (!Own(record, key))
            {
                return null;
            }

            JsonRewriteNode value = record.FindProperty(key)!;
            if (value.Kind == JsonRewriteNodeKind.Null)
            {
                return null;
            }

            if (value.Kind != JsonRewriteNodeKind.Number || !value.TryGetNumber(out double number)
                || !double.IsFinite(number))
            {
                throw Invalid($"Upstream Chat Completions field \"{key}\" is invalid.", $"invalid_{key}");
            }

            return number;
        }
    }
}

