using System.Text;
using System.Text.Json;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.CopilotMessagesWire;

/// <summary>
/// The finite Messages wire -&gt; IR response decoder: text, thinking carriers, tool use/results and
/// the Messages stop-reason and usage shapes.
/// </summary>
public static class CopilotMessagesResponseDecoder
{
    public static ConversationResponse Decode(ReadOnlyMemory<byte> body, List<string> effects)
    {
        JsonParseObserver.IrDecode();
        ArgumentNullException.ThrowIfNull(effects);
        ReadOnlyMemory<byte> payload = body.Span.StartsWith("\uFEFF"u8) ? body[3..] : body;
        JsonRewriteParseResult parsed;
        try
        {
            parsed = JsonRewriteParser.Parse(payload, rejectDuplicateKeys: false);
        }
        catch (JsonException)
        {
            throw new ProxyErrorException(ProxyError.Internal("Invalid upstream Messages response."));
        }

        if (!parsed.Success)
        {
            throw new ProxyErrorException(ProxyError.Internal("Invalid upstream Messages response."));
        }

        JsonRewriteNode root = parsed.Root!;
        if (root.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            throw InvalidShape();
        }

        ConversationText id = ReadOptionalText(root, "id");
        ConversationText model = ReadOptionalText(root, "model");
        ConversationPart[] content = ReadContent(root.FindProperty("content"));
        string? stopReason = ReadOptionalString(root, "stop_reason");
        ConversationText? stopSequence = root.FindProperty("stop_sequence") is { Kind: JsonRewriteNodeKind.StringValue } sequenceNode
            ? ConversationText.FromOwned(sequenceNode.TryGetString(out string? value) ? value ?? string.Empty : string.Empty)
            : null;
        ConversationTokenUsage usage = ReadUsage(root.FindProperty("usage")) ?? default;
        return new ConversationResponse(
            id,
            model,
            content,
            MapStopReason(stopReason),
            usage)
        {
            StopSequence = stopSequence,
        };
    }

    internal static ConversationStopReason MapStopReason(string? reason) => reason switch
    {
        "end_turn" => ConversationStopReason.EndTurn,
        "max_tokens" => ConversationStopReason.MaxTokens,
        "stop_sequence" => ConversationStopReason.StopSequence,
        "tool_use" => ConversationStopReason.ToolUse,
        "pause_turn" => ConversationStopReason.PauseTurn,
        "refusal" => ConversationStopReason.Refusal,
        "model_context_window_exceeded" => ConversationStopReason.Incomplete,
        _ => ConversationStopReason.Unmapped,
    };

    internal static ConversationTokenUsage? ReadUsage(JsonRewriteNode? usage)
    {
        if (usage is null || usage.Kind == JsonRewriteNodeKind.Null)
        {
            return null;
        }

        if (usage.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            throw InvalidShape();
        }

        double? input = ReadOptionalNumber(usage, "input_tokens");
        double? cacheRead = ReadOptionalNumber(usage, "cache_read_input_tokens");
        double? cacheCreation = ReadOptionalNumber(usage, "cache_creation_input_tokens");
        double? output = ReadOptionalNumber(usage, "output_tokens");
        bool inputReported = HasNumber(usage, "input_tokens");
        bool cacheReadReported = HasNumber(usage, "cache_read_input_tokens");
        bool cacheCreationReported = HasNumber(usage, "cache_creation_input_tokens");
        bool outputReported = HasNumber(usage, "output_tokens");
        return BuildUsage(
            input,
            inputReported,
            cacheRead,
            cacheReadReported,
            cacheCreation,
            cacheCreationReported,
            output,
            outputReported);
    }

    internal static ConversationTokenUsage BuildUsage(
        double? input,
        bool inputReported,
        double? cacheRead,
        bool cacheReadReported,
        double? cacheCreation,
        bool cacheCreationReported,
        double? output,
        bool outputReported)
    {
        double? inputTokens = inputReported || cacheReadReported || cacheCreationReported
            ? (input ?? 0) + (cacheRead ?? 0) + (cacheCreation ?? 0)
            : null;
        double? totalTokens = inputTokens is not null || outputReported
            ? (inputTokens ?? 0) + (output ?? 0)
            : null;
        return new ConversationTokenUsage(
            InputTokens: inputTokens,
            OutputTokens: outputReported ? output : null,
            CacheReadInputTokens: cacheReadReported ? cacheRead : null,
            CacheCreationInputTokens: cacheCreationReported ? cacheCreation : null,
            TotalTokens: totalTokens)
        {
            CacheReadInputTokensPresent = cacheReadReported,
        };
    }

    internal static bool HasAnyUsage(ConversationTokenUsage usage) =>
        usage.InputTokens is not null
        || usage.OutputTokens is not null
        || usage.CacheReadInputTokens is not null
        || usage.CacheCreationInputTokens is not null
        || usage.TotalTokens is not null;

    private static ConversationPart[] ReadContent(JsonRewriteNode? content)
    {
        if (content is null || content.Kind == JsonRewriteNodeKind.Null)
        {
            return [];
        }

        if (content.Kind != JsonRewriteNodeKind.Array)
        {
            throw InvalidShape();
        }

        var parts = new List<ConversationPart>(content.Elements!.Count);
        foreach (JsonRewriteNode block in content.Elements)
        {
            if (block.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                throw InvalidShape();
            }

            switch (ReadOptionalString(block, "type") ?? string.Empty)
            {
                case "text":
                    parts.Add(new ConversationPart.TextPart(StringText(block, "text")));
                    break;
                case "thinking":
                    parts.Add(ReadThinking(block));
                    break;
                case "redacted_thinking":
                    {
                        string data = ReadOptionalString(block, "data") ?? string.Empty;
                        parts.Add(new ConversationPart.ReasoningPart
                        {
                            Carrier = new ConversationOpaqueCarrier(
                                ConversationText.FromOwned(data),
                                ConversationCarrierKind.Redacted),
                        });
                        break;
                    }

                case "tool_use":
                    {
                        ConversationText id = StringText(block, "id");
                        ConversationText name = StringText(block, "name");
                        ConversationJson input = block.FindProperty("input") is { Kind: JsonRewriteNodeKind.ObjectValue } inputNode
                            ? ConversationJson.FromOwned(inputNode.RawSpan().ToArray())
                            : ConversationJson.FromOwned("{}"u8.ToArray());
                        parts.Add(new ConversationPart.ToolCallPart(id, name, input));
                        break;
                    }

                case "image":
                    parts.Add(new ConversationPart.TextPart(ConversationText.FromOwned(ImagePlaceholder(block))));
                    break;
                case "tool_result":
                    parts.Add(new ConversationPart.TextPart(ConversationText.FromOwned(RenderToolResult(block))));
                    break;
                default:
                    {
                        string type = ReadOptionalString(block, "type") ?? "unknown";
                        parts.Add(new ConversationPart.TextPart(
                            ConversationText.FromOwned($"[unsupported content block omitted: {type}]")));
                        break;
                    }
            }
        }

        return parts.ToArray();
    }

    private static ConversationPart.ReasoningPart ReadThinking(JsonRewriteNode block)
    {
        ConversationText thinking = StringText(block, "thinking");
        ConversationText? signature = block.FindProperty("signature") is { Kind: JsonRewriteNodeKind.StringValue } signatureNode
            ? ConversationText.FromOwned(signatureNode.TryGetString(out string? value) ? value ?? string.Empty : string.Empty)
            : null;
        return new ConversationPart.ReasoningPart(thinking)
        {
            Carrier = signature is { IsEmpty: false } present
                ? ConversationOpaqueCarrierCodec.Decode(present)
                : null,
        };
    }

    private static string ImagePlaceholder(JsonRewriteNode block)
    {
        string label = "image";
        if (block.FindProperty("source") is { Kind: JsonRewriteNodeKind.ObjectValue } source
            && ReadOptionalString(source, "media_type") is { Length: > 0 } mediaType)
        {
            label = mediaType;
        }

        return $"[unsupported image content omitted: {label}]";
    }

    private static string RenderToolResult(JsonRewriteNode block)
    {
        JsonRewriteNode? content = block.FindProperty("content");
        if (content is null || content.Kind == JsonRewriteNodeKind.Null)
        {
            return string.Empty;
        }

        if (content.Kind == JsonRewriteNodeKind.StringValue)
        {
            return content.TryGetString(out string? text) ? text ?? string.Empty : string.Empty;
        }

        if (content.Kind != JsonRewriteNodeKind.Array)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        bool first = true;
        foreach (JsonRewriteNode part in content.Elements!)
        {
            if (part.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                continue;
            }

            string rendered = (ReadOptionalString(part, "type") ?? string.Empty) switch
            {
                "text" => ReadOptionalString(part, "text") ?? string.Empty,
                "image" => ImagePlaceholder(part),
                _ => $"[unsupported content block omitted: {ReadOptionalString(part, "type") ?? "unknown"}]",
            };
            if (!first)
            {
                builder.Append('\n');
            }

            builder.Append(rendered);
            first = false;
        }

        return builder.ToString();
    }

    private static ConversationText StringText(JsonRewriteNode block, string name)
    {
        ConversationText text = ReadOptionalText(block, name);
        return text;
    }

    private static ConversationText ReadOptionalText(JsonRewriteNode node, string name) =>
        node.FindProperty(name) is { Kind: JsonRewriteNodeKind.StringValue } value
            ? ConversationText.FromOwned(value.TryGetString(out string? text) ? text ?? string.Empty : string.Empty)
            : default;

    private static string? ReadOptionalString(JsonRewriteNode node, string name)
    {
        if (node.FindProperty(name) is not { } value)
        {
            return null;
        }

        if (value.Kind == JsonRewriteNodeKind.Null)
        {
            return null;
        }

        if (value.Kind != JsonRewriteNodeKind.StringValue)
        {
            throw InvalidShape();
        }

        return value.TryGetString(out string? text) ? text : string.Empty;
    }

    private static bool HasNumber(JsonRewriteNode node, string name) =>
        node.FindProperty(name) is { Kind: JsonRewriteNodeKind.Number } value
        && value.TryGetNumber(out double number)
        && double.IsFinite(number);

    private static double? ReadOptionalNumber(JsonRewriteNode node, string name)
    {
        JsonRewriteNode? value = node.FindProperty(name);
        if (value is null || value.Kind == JsonRewriteNodeKind.Null)
        {
            return null;
        }

        if (value.Kind != JsonRewriteNodeKind.Number || !value.TryGetNumber(out double number) || !double.IsFinite(number))
        {
            throw InvalidShape();
        }

        return number;
    }

    private static ProxyErrorException InvalidShape() =>
        new(new ProxyError(
            ProxyErrorKind.TranslationFailure,
            502,
            "Upstream Messages response has an invalid shape.",
            Code: "invalid_upstream_response"));
}
