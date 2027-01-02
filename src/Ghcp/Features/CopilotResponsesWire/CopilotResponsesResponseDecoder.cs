using System.Globalization;
using System.Text.Json;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsJson;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// The finite Responses -> Messages cell (ghc-proxy `responses-to-anthropic.ts:21-219`): output items
/// map to reasoning carriers, tool calls and text, the stop reason follows the response status and
/// the usage splits the cached/written input tokens.
/// </summary>
public static class CopilotResponsesResponseDecoder
{
    /// <summary>The reference's placeholder thinking text (`response-items.ts:39`).</summary>
    public const string ThinkingText = "Thinking...";

    private static readonly JsonReaderOptions ReaderOptions = new() { MaxDepth = 1024 };

    public static ConversationResponse Decode(
        ReadOnlyMemory<byte> body,
        List<string> effects,
        ClientProtocol client = ClientProtocol.AnthropicMessages)
    {
        JsonParseObserver.IrDecode();
        ArgumentNullException.ThrowIfNull(effects);
        try
        {
            ReadOnlyMemory<byte> payload = body.Span.StartsWith("\uFEFF"u8) ? body[3..] : body;
            ConversationJson document = ConversationJson.BorrowFrame(payload);
            ResponsesEnvelope envelope = ReadEnvelope(document, client);
            ConversationPart[] output = ReadOutput(envelope.Output, client);
            if (output.Length == 0 && envelope.OutputText is { IsEmpty: false } fallback)
            {
                output = [new ConversationPart.TextPart(fallback)];
            }

            return new ConversationResponse(
                envelope.Id,
                envelope.Model,
                output,
                envelope.StopReason,
                envelope.Usage ?? default);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            throw new ProxyErrorException(ProxyError.Internal("Invalid upstream Responses response."));
        }
    }

    /// <summary>Maps one Responses result object; shared with the SSE decoder's terminal events.</summary>
    internal static (ConversationPart[] Output, ConversationStopReason Stop, ConversationTokenUsage Usage) MapResult(
        ConversationJson response,
        ClientProtocol client = ClientProtocol.AnthropicMessages)
    {
        JsonParseObserver.IrDecode();
        ResponsesEnvelope envelope = ReadEnvelope(response, client);
        ConversationPart[] output = ReadOutput(envelope.Output, client);
        if (output.Length == 0 && envelope.OutputText is { IsEmpty: false } fallback)
        {
            output = [new ConversationPart.TextPart(fallback)];
        }

        return (output, envelope.StopReason, envelope.Usage ?? default);
    }

    /// <summary>The stop reason and usage of one Responses result object, without mapping its output.</summary>
    internal static (ConversationStopReason Stop, ConversationTokenUsage Usage) MapTerminal(
        ConversationJson response,
        ClientProtocol client = ClientProtocol.AnthropicMessages)
    {
        JsonParseObserver.IrDecode();
        ResponsesEnvelope envelope = ReadEnvelope(response, client);
        return (envelope.StopReason, envelope.Usage ?? default);
    }

    private static ResponsesEnvelope ReadEnvelope(ConversationJson body, ClientProtocol client)
    {
        // `Utf8JsonReader` throws on an empty final block instead of reading no token, so a missing
        // envelope (`{"type":"response.completed"}`) is rejected as a shape violation, not a parse one.
        if (body.IsEmpty)
        {
            throw ResponsesShapeException.Unexpected();
        }

        var reader = new Utf8JsonReader(body.Span, ReaderOptions);
        Require(reader.Read() && reader.TokenType == JsonTokenType.StartObject);
        ConversationText id = default;
        ConversationText model = default;
        ConversationText status = default;
        ConversationText incompleteReason = default;
        ConversationText outputText = default;
        ConversationTokenUsage? usage = null;
        ConversationJson output = default;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("id"u8))
            {
                reader.Read();
                id = ConversationText.FromToken(body, ref reader);
            }
            else if (reader.ValueTextEquals("model"u8))
            {
                reader.Read();
                model = ConversationText.FromToken(body, ref reader);
            }
            else if (reader.ValueTextEquals("status"u8))
            {
                reader.Read();
                status = ConversationText.FromToken(body, ref reader);
            }
            else if (reader.ValueTextEquals("incomplete_details"u8))
            {
                reader.Read();
                incompleteReason = ReadIncompleteReason(body, ref reader);
            }
            else if (reader.ValueTextEquals("output_text"u8))
            {
                reader.Read();
                outputText = ConversationText.FromToken(body, ref reader);
            }
            else if (reader.ValueTextEquals("usage"u8))
            {
                reader.Read();
                usage = ReadUsage(body, ref reader, client);
            }
            else if (reader.ValueTextEquals("output"u8))
            {
                reader.Read();
                output = body.ReadValue(ref reader);
            }
            else
            {
                reader.Skip();
            }
        }

        return new ResponsesEnvelope(
            id,
            model,
            output,
            outputText,
            MapStopReason(status.Decode(), incompleteReason.Decode(), output, client),
            usage);
    }

    private static ConversationText ReadIncompleteReason(ConversationJson details, ref Utf8JsonReader reader)
    {
        ConversationText reason = default;
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            reader.Skip();
            return reason;
        }

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("reason"u8))
            {
                reader.Read();
                reason = ConversationText.FromToken(details, ref reader);
                continue;
            }

            reader.Skip();
        }

        return reason;
    }

    private static ConversationStopReason MapStopReason(
        string status,
        string incompleteReason,
        ConversationJson output,
        ClientProtocol client)
    {
        if (string.Equals(status, "completed", StringComparison.Ordinal))
        {
            return HasFunctionCall(output) ? ConversationStopReason.ToolUse : ConversationStopReason.EndTurn;
        }

        if (string.Equals(status, "failed", StringComparison.Ordinal))
        {
            return client == ClientProtocol.OpenAiChat ? ConversationStopReason.Failed : ConversationStopReason.None;
        }

        if (string.Equals(status, "incomplete", StringComparison.Ordinal))
        {
            if (string.Equals(incompleteReason, "max_output_tokens", StringComparison.Ordinal))
            {
                return ConversationStopReason.MaxTokens;
            }

            if (string.Equals(incompleteReason, "content_filter", StringComparison.Ordinal))
            {
                return client == ClientProtocol.OpenAiChat
                    ? ConversationStopReason.ContentFilter
                    : ConversationStopReason.EndTurn;
            }
        }

        return ConversationStopReason.None;
    }

    private static bool HasFunctionCall(ConversationJson output)
    {
        if (output.IsEmpty)
        {
            return false;
        }

        var reader = new Utf8JsonReader(output.Span, ReaderOptions);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
        {
            return false;
        }

        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                reader.Skip();
                continue;
            }

            ConversationJson item = output.ReadValue(ref reader);
            if (string.Equals(ReadString(item, "type"u8), "function_call", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static ConversationPart[] ReadOutput(ConversationJson output, ClientProtocol client)
    {
        if (output.IsEmpty)
        {
            return [];
        }

        var reader = new Utf8JsonReader(output.Span, ReaderOptions);
        Require(reader.Read() && reader.TokenType == JsonTokenType.StartArray);
        var parts = new List<ConversationPart>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                reader.Skip();
                continue;
            }

            ConversationJson item = output.ReadValue(ref reader);
            if (client == ClientProtocol.OpenAiChat
                && string.Equals(ReadString(item, "type"u8), "message", StringComparison.Ordinal))
            {
                parts.AddRange(ReadMessageParts(item));
                continue;
            }

            ConversationPart? part = MapItem(item, client);
            if (part is not null)
            {
                parts.Add(part);
            }
        }

        return parts.ToArray();
    }

    private static ConversationPart? MapItem(ConversationJson item, ClientProtocol client)
    {
        string type = ReadString(item, "type"u8) ?? string.Empty;
        switch (type)
        {
            case "reasoning":
                {
                    ConversationText? summary = ExtractReasoningText(item, client);
                    if (summary is null)
                    {
                        return null;
                    }

                    return new ConversationPart.ReasoningPart(summary.Value)
                    {
                        Carrier = ReasoningCarrier(item),
                    };
                }

            case "function_call":
                {
                    ConversationText? name = ReadTextField(item, "name"u8);
                    ConversationText? callId = ReadTextField(item, "call_id"u8);
                    if (name is null || name.Value.IsEmpty || callId is null || callId.Value.IsEmpty)
                    {
                        return null;
                    }

                    var part = new ConversationPart.ToolCallPart(callId.Value, name.Value, ParseArguments(item));
                    if (client == ClientProtocol.OpenAiChat
                        && ReadTextField(item, "arguments"u8) is { } arguments)
                    {
                        part = part with { ArgumentsText = arguments };
                    }

                    return part;
                }

            case "message":
                {
                    ConversationText? text = CombineMessageText(item);
                    return text is null || text.Value.IsEmpty ? null : new ConversationPart.TextPart(text.Value);
                }

            case "compaction":
                {
                    if (client == ClientProtocol.OpenAiChat)
                    {
                        return null;
                    }

                    ConversationText? id = ReadTextField(item, "id"u8);
                    ConversationText? encrypted = ReadTextField(item, "encrypted_content"u8);
                    if (id is null || id.Value.IsEmpty || encrypted is null || encrypted.Value.IsEmpty)
                    {
                        return null;
                    }

                    return new ConversationPart.ReasoningPart(ConversationText.FromOwned(ThinkingText))
                    {
                        Carrier = new ConversationOpaqueCarrier(
                            ConversationText.FromOwned(
                                $"cm1#{encrypted.Value.Decode()}@{id.Value.Decode()}"),
                            ConversationCarrierKind.Compaction,
                            encrypted,
                            id),
                    };
                }

            default:
                return null;
        }
    }

    private static ConversationOpaqueCarrier ReasoningCarrier(ConversationJson item)
    {
        ConversationText? id = ReadTextField(item, "id"u8);
        ConversationText encrypted = ReadTextField(item, "encrypted_content"u8) ?? default;
        string signature = $"{encrypted.Decode()}@{id?.Decode() ?? string.Empty}";
        return new ConversationOpaqueCarrier(
            ConversationText.FromOwned(signature),
            ConversationCarrierKind.Reasoning,
            encrypted.IsEmpty ? null : encrypted,
            id);
    }

    /// <summary>The reference's joined summary text, or <c>null</c> when the trimmed text is empty.</summary>
    private static ConversationText? ExtractReasoningText(ConversationJson item, ClientProtocol client)
    {
        if (item.IsEmpty)
        {
            return client == ClientProtocol.OpenAiChat ? null : ConversationText.FromOwned(ThinkingText);
        }

        var reader = new Utf8JsonReader(item.Span, ReaderOptions);
        Require(reader.Read() && reader.TokenType == JsonTokenType.StartObject);
        ConversationJson summary = default;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("summary"u8))
            {
                reader.Read();
                summary = item.ReadValue(ref reader);
                continue;
            }

            reader.Skip();
        }

        if (summary.IsEmpty)
        {
            return client == ClientProtocol.OpenAiChat ? null : ConversationText.FromOwned(ThinkingText);
        }

        var summaryReader = new Utf8JsonReader(summary.Span, ReaderOptions);
        if (!summaryReader.Read() || summaryReader.TokenType != JsonTokenType.StartArray)
        {
            return client == ClientProtocol.OpenAiChat ? null : ConversationText.FromOwned(ThinkingText);
        }

        var text = new System.Text.StringBuilder();
        bool any = false;
        while (summaryReader.Read() && summaryReader.TokenType != JsonTokenType.EndArray)
        {
            if (summaryReader.TokenType != JsonTokenType.StartObject)
            {
                summaryReader.Skip();
                continue;
            }

            ConversationJson block = summary.ReadValue(ref summaryReader);
            if (ReadTextField(block, "text"u8) is { } segment)
            {
                text.Append(segment.Decode());
                any = true;
            }
        }

        if (!any)
        {
            return client == ClientProtocol.OpenAiChat ? null : ConversationText.FromOwned(ThinkingText);
        }

        string joined = TrimJs(text.ToString());
        return joined.Length == 0 ? null : ConversationText.FromOwned(joined);
    }

    private static List<ConversationPart> ReadMessageParts(ConversationJson item)
    {
        var parts = new List<ConversationPart>();
        if (item.IsEmpty)
        {
            return parts;
        }

        var reader = new Utf8JsonReader(item.Span, ReaderOptions);
        Require(reader.Read() && reader.TokenType == JsonTokenType.StartObject);
        ConversationJson content = default;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("content"u8))
            {
                reader.Read();
                content = item.ReadValue(ref reader);
                continue;
            }

            reader.Skip();
        }

        if (content.IsEmpty)
        {
            return parts;
        }

        var contentReader = new Utf8JsonReader(content.Span, ReaderOptions);
        if (!contentReader.Read() || contentReader.TokenType != JsonTokenType.StartArray)
        {
            return parts;
        }

        while (contentReader.Read() && contentReader.TokenType != JsonTokenType.EndArray)
        {
            if (contentReader.TokenType != JsonTokenType.StartObject)
            {
                contentReader.Skip();
                continue;
            }

            ConversationJson block = content.ReadValue(ref contentReader);
            string? type = ReadString(block, "type"u8);
            if (type == "refusal")
            {
                if (ReadTextField(block, "refusal"u8) is { } refusal)
                {
                    parts.Add(new ConversationPart.RefusalPart(refusal));
                }

                continue;
            }

            ConversationText? value = type == "output_text"
                ? ReadTextField(block, "text"u8)
                : type == "text"
                    ? ReadTextField(block, "text"u8)
                    : null;
            if (value is { } segment)
            {
                parts.Add(new ConversationPart.TextPart(segment));
            }
        }

        return parts;
    }

    private static ConversationText? CombineMessageText(ConversationJson item)
    {
        if (item.IsEmpty)
        {
            return null;
        }

        var reader = new Utf8JsonReader(item.Span, ReaderOptions);
        Require(reader.Read() && reader.TokenType == JsonTokenType.StartObject);
        ConversationJson content = default;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals("content"u8))
            {
                reader.Read();
                content = item.ReadValue(ref reader);
                continue;
            }

            reader.Skip();
        }

        if (content.IsEmpty)
        {
            return null;
        }

        var contentReader = new Utf8JsonReader(content.Span, ReaderOptions);
        if (!contentReader.Read() || contentReader.TokenType != JsonTokenType.StartArray)
        {
            return null;
        }

        var text = new System.Text.StringBuilder();
        bool any = false;
        while (contentReader.Read() && contentReader.TokenType != JsonTokenType.EndArray)
        {
            if (contentReader.TokenType != JsonTokenType.StartObject)
            {
                contentReader.Skip();
                continue;
            }

            ConversationJson block = content.ReadValue(ref contentReader);
            string? type = ReadString(block, "type"u8);
            ConversationText? value = type switch
            {
                "output_text" => ReadTextField(block, "text"u8),
                "refusal" => ReadTextField(block, "refusal"u8),
                _ => ReadTextField(block, "text"u8),
            };
            if (value is { } segment)
            {
                text.Append(segment.Decode());
                any = true;
            }
        }

        return any ? ConversationText.FromOwned(text.ToString()) : null;
    }

    /// <summary>
    /// `JSON.parse` of the arguments like the reference: an object stays itself, an array becomes
    /// `{"arguments": [...]}`, anything else or a parse failure becomes `{"raw_arguments": "..."}`.
    /// </summary>
    private static ConversationJson ParseArguments(ConversationJson item)
    {
        ConversationText? raw = ReadTextField(item, "arguments"u8);
        string text = raw?.Decode() ?? string.Empty;
        if (text.Trim().Length == 0)
        {
            return ConversationJson.FromOwned("{}"u8.ToArray());
        }

        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(
            System.Text.Encoding.UTF8.GetBytes(text), rejectDuplicateKeys: false);
        if (parsed.Success && parsed.Root is { } root)
        {
            if (root.Kind == JsonRewriteNodeKind.ObjectValue)
            {
                return ConversationJson.FromOwned(JsJsonWriter.Canonicalize(text));
            }

            if (root.Kind == JsonRewriteNodeKind.Array)
            {
                return ConversationJson.FromOwned(
                    System.Text.Encoding.UTF8.GetBytes(
                        $"{{\"arguments\":{JsJsonWriter.Stringify(root.RawSpan().Span)}}}"));
            }
        }

        var buffer = new System.Buffers.ArrayBufferWriter<byte>(text.Length + 32);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("raw_arguments");
            JsJsonWriter.WriteString(writer, text);
            writer.WriteEndObject();
        }

        return ConversationJson.FromOwned(buffer.WrittenMemory.ToArray());
    }

    private static ConversationTokenUsage? ReadUsage(ConversationJson body, ref Utf8JsonReader reader, ClientProtocol client)
    {
        ConversationJson usage = body.ReadValue(ref reader);
        if (usage.IsEmpty)
        {
            return null;
        }

        var usageReader = new Utf8JsonReader(usage.Span, ReaderOptions);
        if (!usageReader.Read())
        {
            return null;
        }

        // OpenAI documents `usage: null` for `response.created`, and the reference treats a null
        // usage like an absent one (`responses-stream-translator.ts:95-118`, `responses-to-anthropic.ts:200-219`).
        if (usageReader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        Require(usageReader.TokenType == JsonTokenType.StartObject);
        double? inputTokens = null;
        double? outputTokens = null;
        double? cached = null;
        bool cachedPresent = false;
        double? written = null;
        double? total = null;
        double? reasoning = null;
        while (usageReader.Read() && usageReader.TokenType == JsonTokenType.PropertyName)
        {
            if (usageReader.ValueTextEquals("input_tokens"u8))
            {
                usageReader.Read();
                inputTokens = ReadTokenCount(ref usageReader);
            }
            else if (usageReader.ValueTextEquals("output_tokens"u8))
            {
                usageReader.Read();
                outputTokens = ReadTokenCount(ref usageReader);
            }
            else if (usageReader.ValueTextEquals("input_tokens_details"u8))
            {
                usageReader.Read();
                ConversationJson details = usage.ReadValue(ref usageReader);
                cached = ReadNumber(details, "cached_tokens"u8, out bool present);
                cachedPresent = present;
                written = ReadNumber(details, "cache_write_tokens"u8, out _);
            }
            else if (usageReader.ValueTextEquals("total_tokens"u8))
            {
                usageReader.Read();
                total = ReadTokenCount(ref usageReader);
            }
            else if (usageReader.ValueTextEquals("output_tokens_details"u8))
            {
                usageReader.Read();
                ConversationJson details = usage.ReadValue(ref usageReader);
                reasoning = ReadNumber(details, "reasoning_tokens"u8, out _);
            }
            else
            {
                usageReader.Skip();
            }
        }

        if (client == ClientProtocol.OpenAiChat)
        {
            return new ConversationTokenUsage(
                InputTokens: inputTokens,
                OutputTokens: outputTokens,
                CacheReadInputTokens: cached,
                ReasoningTokens: reasoning,
                TotalTokens: total)
            {
                CacheReadInputTokensPresent = cachedPresent,
            };
        }

        double input = inputTokens ?? 0;
        return new ConversationTokenUsage(
            InputTokens: input - (cached ?? 0),
            OutputTokens: outputTokens ?? 0,
            CacheReadInputTokens: cached,
            CacheCreationInputTokens: written is > 0 ? written : null)
        {
            CacheReadInputTokensPresent = cachedPresent,
        };
    }

    private static double? ReadNumber(ConversationJson body, ReadOnlySpan<byte> name, out bool present)
    {
        present = false;
        if (body.IsEmpty)
        {
            return null;
        }

        var reader = new Utf8JsonReader(body.Span, ReaderOptions);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return null;
        }

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals(name))
            {
                reader.Read();
                present = true;
                return reader.TokenType == JsonTokenType.Number ? reader.GetDouble() : null;
            }

            reader.Skip();
        }

        return null;
    }

    internal static string? ReadString(ConversationJson body, ReadOnlySpan<byte> name) =>
        ReadTextField(body, name)?.Decode();

    internal static ConversationText? ReadTextField(ConversationJson body, ReadOnlySpan<byte> name)
    {
        if (body.IsEmpty)
        {
            return null;
        }

        var reader = new Utf8JsonReader(body.Span, ReaderOptions);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return null;
        }

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            if (reader.ValueTextEquals(name))
            {
                reader.Read();
                return reader.TokenType == JsonTokenType.String ? ConversationText.FromToken(body, ref reader) : null;
            }

            reader.Skip();
        }

        return null;
    }

    private static string TrimJs(string value) => SubagentMarkerText.TrimStartJs(SubagentMarkerText.TrimEndJs(value));

    private static void Require(bool condition)
    {
        if (!condition)
        {
            throw ResponsesShapeException.Unexpected();
        }
    }

    /// <summary>
    /// A token count is a JSON number, or <c>null</c> for an absent count (0, as the reference's
    /// <c>?? 0</c> does); any other token is a shape violation (parity delta
    /// <c>messages-responses-stream-shape-error</c>).
    /// </summary>
    private static double? ReadTokenCount(ref Utf8JsonReader reader) =>
        reader.TokenType switch
        {
            JsonTokenType.Number => reader.GetDouble(),
            JsonTokenType.Null => null,
            _ => throw ResponsesShapeException.Unexpected(),
        };

    private readonly record struct ResponsesEnvelope(
        ConversationText Id,
        ConversationText Model,
        ConversationJson Output,
        ConversationText OutputText,
        ConversationStopReason StopReason,
        ConversationTokenUsage? Usage);
}
