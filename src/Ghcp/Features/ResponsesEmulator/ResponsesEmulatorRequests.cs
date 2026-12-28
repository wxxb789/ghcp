using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.ResponsesEmulator;

/// <summary>
/// The emulator request seam: request preparation, continuation resolution, output-to-input
/// conversion, decoration inputs, effective-input extraction and state persistence.
/// </summary>
public static class ResponsesEmulatorRequests
{
    public const string BackgroundMessage =
        "background mode is not supported by the responses official emulator.";

    public const string UnknownPreviousResponseMessage =
        "The selected previous_response_id could not be resolved.";

    public const string UnknownConversationMessage =
        "The selected conversation could not be resolved.";

    public const string PreviousNotInConversationMessage =
        "The selected previous_response_id does not belong to the selected conversation.";

    public const string MissingStoredInputItemsMessage =
        "The selected previous_response_id is missing stored input items.";

    private static readonly HashSet<string> ServiceTiers =
        new(StringComparer.Ordinal) { "auto", "default", "flex", "scale", "priority" };

    public static ResponsesEmulatorPreparedRequest Prepare(
        JsonRewriteNode root,
        ResponsesEmulatorState state,
        TimeProvider? clock = null,
        int ttlSeconds = 14400)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(state);
        _ = clock;
        _ = ttlSeconds;
        JsonObject payload = ToObject(root);
        return PreparePayload(payload, state);
    }

    public static JsonObject GetStoredResponseOrThrow(ResponsesEmulatorState state, string responseId)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.GetResponse(responseId)
            ?? throw ResponsesEmulatorErrors.NotFound($"No response found with id '{responseId}'.");
    }

    public static void Persist(
        ResponsesEmulatorState state,
        JsonObject decoratedResponse,
        JsonArray effectiveInputItems)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(decoratedResponse);
        ArgumentNullException.ThrowIfNull(effectiveInputItems);
        state.SetResponse(decoratedResponse);
        string responseId = ResponsesEmulatorJson.RequiredString(decoratedResponse, "id");
        if (decoratedResponse["conversation"] is JsonObject conversation
            && ResponsesEmulatorJson.TryConversationId(conversation, out string? conversationId))
        {
            state.SetConversation(conversation);
            state.SetConversationHead(conversationId!, responseId);
        }

        state.SetInputItems(responseId, effectiveInputItems);
    }

    /// <summary>Effective input items for a native Responses wire attempt: the final encoded body's input array.</summary>
    public static JsonArray ExtractNativeEffectiveInput(ReadOnlyMemory<byte> finalBody)
    {
        try
        {
            JsonNode? parsed = ResponsesEmulatorJson.Parse(finalBody);
            if (parsed is JsonObject root && root["input"] is JsonArray input)
            {
                return (JsonArray)input.DeepClone();
            }
        }
        catch (JsonException)
        {
        }

        return new JsonArray();
    }

    /// <summary>Effective input items for a translated bridge cell: op-1 marker strip only.</summary>
    public static JsonArray ExtractBridgeEffectiveInput(JsonArray expandedInput)
    {
        ArgumentNullException.ThrowIfNull(expandedInput);
        return StripInputNode(expandedInput) as JsonArray ?? new JsonArray();
    }

    internal static JsonArray NormalizeInput(JsonNode? input)
    {
        if (input is null)
        {
            return new JsonArray();
        }

        if (ResponsesEmulatorJson.TryGetString(input, out string? text))
        {
            if (string.IsNullOrEmpty(text))
            {
                return new JsonArray();
            }

            var normalized = new JsonArray();
            ResponsesEmulatorJson.Add(normalized, new JsonObject
            {
                ["type"] = "message",
                ["role"] = "user",
                ["content"] = text,
            });
            return normalized;
        }

        if (input is JsonArray array)
        {
            return (JsonArray)array.DeepClone();
        }

        return new JsonArray();
    }

    internal static JsonArray ResolveEffectiveInputItemsForInputTokens(
        JsonRewriteNode root,
        ResponsesEmulatorState state)
    {
        JsonObject payload = ToObject(root);
        RejectUnsupportedBackground(payload);
        JsonArray normalizedInput = NormalizeInput(StripInputNode(payload["input"]));
        ResolvedContinuation continuation = ResolveContinuation(payload, state);
        return continuation.SourceResponseId is { } sourceId
            ? Concat(BuildContinuationHistory(state, sourceId), normalizedInput)
            : normalizedInput;
    }

    internal static JsonArray CurrentInputFromRoot(JsonRewriteNode root)
    {
        JsonObject payload = ToObject(root);
        return NormalizeInput(payload["input"]);
    }

    internal static JsonObject ToObject(JsonRewriteNode root)
    {
        byte[] encoded = JsonRewriteSerializer.Serialize(root);
        return ResponsesEmulatorJson.ParseObject(encoded);
    }

    internal static void RejectUnsupportedBackground(JsonObject payload)
    {
        if (payload["background"] is JsonValue value && value.GetValueKind() == JsonValueKind.True)
        {
            throw ResponsesEmulatorErrors.InvalidRequest(BackgroundMessage, "background", "unsupported_background_mode");
        }
    }

    private static ResponsesEmulatorPreparedRequest PreparePayload(JsonObject payload, ResponsesEmulatorState state)
    {
        RejectUnsupportedBackground(payload);
        JsonArray normalizedCurrentInput = NormalizeInput(payload["input"]);
        ResolvedContinuation continuation = ResolveContinuation(payload, state);
        JsonObject conversation = continuation.Conversation ?? CreateConversationRef();
        JsonArray history = continuation.SourceResponseId is { } sourceId
            ? BuildContinuationHistory(state, sourceId)
            : new JsonArray();
        bool shouldStore = !(payload["store"] is JsonValue storeValue
            && storeValue.GetValueKind() == JsonValueKind.False);
        string? previousResponseId = ResponsesEmulatorJson.TryGetString(
            continuation.PreviousResponse?["id"],
            out string? previousId)
                ? previousId
                : null;

        JsonArray expandedInput = Concat(history, normalizedCurrentInput);
        var upstream = (JsonObject)payload.DeepClone();
        upstream.Remove("background");
        upstream.Remove("conversation");
        upstream.Remove("previous_response_id");
        upstream.Remove("store");
        upstream["input"] = expandedInput.DeepClone();

        JsonNode? truncation = payload["truncation"]?.DeepClone();
        string? user = ResponsesEmulatorJson.TryGetString(payload["user"], out string? userText) ? userText : null;
        string? serviceTier = ResponsesEmulatorJson.TryGetString(payload["service_tier"], out string? tier)
            && tier is not null
            && ServiceTiers.Contains(tier)
                ? tier
                : null;
        var decoration = new ResponsesResponseDecoration(
            Model: string.Empty,
            PreviousResponseId: previousResponseId,
            Conversation: (JsonObject)conversation.DeepClone(),
            Truncation: truncation,
            Store: shouldStore,
            User: user,
            ServiceTier: serviceTier);
        return new ResponsesEmulatorPreparedRequest
        {
            UpstreamPayload = upstream,
            Conversation = (JsonObject)conversation.DeepClone(),
            PreviousResponseId = previousResponseId,
            ShouldStore = shouldStore,
            Decoration = decoration,
            ExpandedInput = (JsonArray)expandedInput.DeepClone(),
        };
    }

    private static ResolvedContinuation ResolveContinuation(JsonObject payload, ResponsesEmulatorState state)
    {
        string? previousId = ResponsesEmulatorJson.TryGetString(payload["previous_response_id"], out string? id)
            ? id
            : null;
        JsonObject? previousResponse = ResolvePreviousResponse(state, previousId);
        JsonObject? conversation = ResolveConversation(payload["conversation"], previousResponse, state);
        string? sourceId = ResolveContinuationSourceResponseId(previousResponse, conversation, state);
        return new ResolvedContinuation(previousResponse, conversation, sourceId);
    }

    private static JsonObject? ResolvePreviousResponse(ResponsesEmulatorState state, string? previousResponseId)
    {
        if (string.IsNullOrEmpty(previousResponseId))
        {
            return null;
        }

        return state.GetResponse(previousResponseId)
            ?? throw ResponsesEmulatorErrors.InvalidRequest(UnknownPreviousResponseMessage, "previous_response_id");
    }

    private static JsonObject? ResolveConversation(
        JsonNode? conversationValue,
        JsonObject? previousResponse,
        ResponsesEmulatorState state)
    {
        if (TryConversationId(conversationValue, out string? conversationId))
        {
            JsonObject existing = state.GetConversation(conversationId!)
                ?? throw ResponsesEmulatorErrors.InvalidRequest(UnknownConversationMessage, "conversation");
            if (TryPreviousConversationId(previousResponse, out string? previousConversationId)
                && !string.Equals(previousConversationId, conversationId, StringComparison.Ordinal))
            {
                throw ResponsesEmulatorErrors.InvalidRequest(PreviousNotInConversationMessage, "previous_response_id");
            }

            return existing;
        }

        return PreviousConversation(previousResponse);
    }

    private static string? ResolveContinuationSourceResponseId(
        JsonObject? previousResponse,
        JsonObject? conversation,
        ResponsesEmulatorState state)
    {
        if (previousResponse is not null)
        {
            return ResponsesEmulatorJson.TryGetString(previousResponse["id"], out string? id) ? id : null;
        }

        if (conversation is null || !ResponsesEmulatorJson.TryConversationId(conversation, out string? conversationId))
        {
            return null;
        }

        string? head = state.GetConversationHead(conversationId!);
        if (string.IsNullOrEmpty(head))
        {
            throw ResponsesEmulatorErrors.InvalidRequest(UnknownConversationMessage, "conversation");
        }

        return head;
    }

    private static JsonArray BuildContinuationHistory(ResponsesEmulatorState state, string responseId)
    {
        JsonObject previousResponse = GetStoredResponseOrThrow(state, responseId);
        JsonArray previousInput = state.GetInputItems(responseId)
            ?? throw ResponsesEmulatorErrors.InvalidRequest(MissingStoredInputItemsMessage, "previous_response_id");
        return Concat(previousInput, ConvertOutputItemsToInput(previousResponse["output"]));
    }

    private static JsonArray ConvertOutputItemsToInput(JsonNode? output)
    {
        var result = new JsonArray();
        if (output is not JsonArray items)
        {
            return result;
        }

        foreach (JsonNode? itemNode in items)
        {
            if (itemNode is not JsonObject item
                || !ResponsesEmulatorJson.TryGetString(item["type"], out string? type))
            {
                continue;
            }

            switch (type)
            {
                case "message":
                    ResponsesEmulatorJson.Add(result, ConvertMessage(item));
                    break;
                case "function_call":
                    ResponsesEmulatorJson.Add(result, ConvertFunctionCall(item));
                    break;
                case "custom_tool_call":
                    ResponsesEmulatorJson.Add(result, item.DeepClone());
                    break;
                case "reasoning":
                    if (ConvertReasoning(item) is { } reasoning)
                    {
                        ResponsesEmulatorJson.Add(result, reasoning);
                    }

                    break;
                case "compaction":
                    ResponsesEmulatorJson.Add(result, ConvertCompaction(item));
                    break;
            }
        }

        return result;
    }

    private static JsonObject ConvertMessage(JsonObject item)
    {
        var converted = new JsonObject
        {
            ["type"] = "message",
        };
        CopyIfPresent(item, converted, "role");
        CopyIfPresent(item, converted, "status");
        if (item["phase"] is { } phase && IsJsTruthy(phase))
        {
            converted["phase"] = phase.DeepClone();
        }

        var content = new JsonArray();
        if (item["content"] is JsonArray parts)
        {
            foreach (JsonNode? partNode in parts)
            {
                if (partNode is JsonObject part
                    && ResponsesEmulatorJson.TryGetString(part["type"], out string? partType)
                    && partType == "output_text"
                    && ResponsesEmulatorJson.TryGetString(part["text"], out string? text))
                {
                    ResponsesEmulatorJson.Add(content, new JsonObject
                    {
                        ["type"] = "output_text",
                        ["text"] = text,
                    });
                }
                else if (partNode is not null)
                {
                    ResponsesEmulatorJson.Add(content, partNode.DeepClone());
                }
            }
        }

        converted["content"] = content;
        return converted;
    }

    private static JsonObject ConvertFunctionCall(JsonObject item)
    {
        var converted = new JsonObject
        {
            ["type"] = "function_call",
        };
        CopyIfPresent(item, converted, "call_id");
        CopyIfPresent(item, converted, "name");
        if (item.ContainsKey("namespace")
            && ResponsesEmulatorJson.TryGetString(item["namespace"], out string? ns))
        {
            converted["namespace"] = ns;
        }

        CopyIfPresent(item, converted, "arguments");
        CopyIfPresent(item, converted, "status");
        return converted;
    }

    private static JsonObject? ConvertReasoning(JsonObject item)
    {
        if (item["encrypted_content"] is not { } encrypted || !IsJsTruthy(encrypted))
        {
            return null;
        }

        var converted = new JsonObject();
        CopyIfPresent(item, converted, "id");
        converted["type"] = "reasoning";
        var summary = new JsonArray();
        if (item["summary"] is JsonArray entries)
        {
            foreach (JsonNode? entryNode in entries)
            {
                if (entryNode is JsonObject entry
                    && ResponsesEmulatorJson.TryGetString(entry["text"], out string? text))
                {
                    ResponsesEmulatorJson.Add(summary, new JsonObject
                    {
                        ["type"] = "summary_text",
                        ["text"] = text,
                    });
                }
            }
        }

        converted["summary"] = summary;
        converted["encrypted_content"] = encrypted.DeepClone();
        return converted;
    }

    private static JsonObject ConvertCompaction(JsonObject item)
    {
        var converted = new JsonObject();
        CopyIfPresent(item, converted, "id");
        converted["type"] = "compaction";
        CopyIfPresent(item, converted, "encrypted_content");
        return converted;
    }

    private static void CopyIfPresent(JsonObject source, JsonObject target, string property)
    {
        if (source.ContainsKey(property))
        {
            target[property] = source[property]?.DeepClone();
        }
    }

    private static JsonNode? StripInputNode(JsonNode? input)
    {
        if (input is null)
        {
            return null;
        }

        if (ResponsesEmulatorJson.TryGetString(input, out string? text))
        {
            string stripped = SubagentMarkerText.Strip(text ?? string.Empty, out _);
            return JsonValue.Create(stripped);
        }

        if (input is not JsonArray array)
        {
            return input.DeepClone();
        }

        var keptItems = new JsonArray();
        foreach (JsonNode? itemNode in array)
        {
            if (itemNode is not JsonObject item
                || !ResponsesEmulatorJson.TryGetString(item["type"], out string? type)
                || type != "message")
            {
                if (itemNode is not null)
                {
                    ResponsesEmulatorJson.Add(keptItems, itemNode.DeepClone());
                }

                continue;
            }

            JsonObject? converted = StripMessage(item);
            if (converted is not null)
            {
                ResponsesEmulatorJson.Add(keptItems, converted);
            }
        }

        return keptItems;
    }

    private static JsonObject? StripMessage(JsonObject item)
    {
        JsonNode? content = item["content"];
        if (ResponsesEmulatorJson.TryGetString(content, out string? contentText))
        {
            string stripped = SubagentMarkerText.Strip(contentText ?? string.Empty, out _);
            if (stripped.Length == 0)
            {
                return null;
            }

            var result = (JsonObject)item.DeepClone();
            result["content"] = stripped;
            return result;
        }

        if (content is not JsonArray parts)
        {
            return (JsonObject)item.DeepClone();
        }

        var keptParts = new JsonArray();
        foreach (JsonNode? partNode in parts)
        {
            if (partNode is JsonObject part
                && ResponsesEmulatorJson.TryGetString(part["type"], out string? partType)
                && partType is "input_text" or "output_text"
                && ResponsesEmulatorJson.TryGetString(part["text"], out string? partText))
            {
                string stripped = SubagentMarkerText.Strip(partText ?? string.Empty, out _);
                if (stripped.Length == 0)
                {
                    continue;
                }

                var strippedPart = (JsonObject)part.DeepClone();
                strippedPart["text"] = stripped;
                ResponsesEmulatorJson.Add(keptParts, strippedPart);
            }
            else if (partNode is not null)
            {
                ResponsesEmulatorJson.Add(keptParts, partNode.DeepClone());
            }
        }

        if (keptParts.Count == 0)
        {
            return null;
        }

        var resultItem = (JsonObject)item.DeepClone();
        resultItem["content"] = keptParts;
        return resultItem;
    }

    private static bool IsJsTruthy(JsonNode node)
    {
        if (node is JsonValue value)
        {
            return value.GetValueKind() switch
            {
                JsonValueKind.Null or JsonValueKind.False => false,
                JsonValueKind.True => true,
                JsonValueKind.Number => value.TryGetValue<double>(out double number) && number != 0 && !double.IsNaN(number),
                JsonValueKind.String => !string.IsNullOrEmpty(value.GetValue<string>()),
                _ => true,
            };
        }

        return true;
    }

    private static JsonArray Concat(JsonArray first, JsonArray second)
    {
        var result = new JsonArray();
        foreach (JsonNode? item in first)
        {
            ResponsesEmulatorJson.Add(result, item?.DeepClone());
        }

        foreach (JsonNode? item in second)
        {
            ResponsesEmulatorJson.Add(result, item?.DeepClone());
        }

        return result;
    }

    private static JsonObject CreateConversationRef() =>
        new() { ["id"] = "conv_" + Guid.NewGuid().ToString("N") };

    private static bool TryConversationId(JsonNode? node, out string? conversationId)
    {
        conversationId = null;
        if (ResponsesEmulatorJson.TryGetString(node, out string? text))
        {
            if (!string.IsNullOrEmpty(text))
            {
                conversationId = text;
                return true;
            }

            return false;
        }

        return node is JsonObject obj
            && ResponsesEmulatorJson.TryGetString(obj["id"], out string? id)
            && !string.IsNullOrEmpty(id)
            && (conversationId = id) is not null;
    }

    private static bool TryPreviousConversationId(JsonObject? previousResponse, out string? conversationId)
    {
        conversationId = null;
        if (previousResponse?["conversation"] is not { } conversation)
        {
            return false;
        }

        return TryConversationId(conversation, out conversationId);
    }

    private static JsonObject? PreviousConversation(JsonObject? previousResponse)
    {
        if (previousResponse?["conversation"] is not { } conversation)
        {
            return null;
        }

        if (conversation is JsonObject obj)
        {
            return (JsonObject)obj.DeepClone();
        }

        if (ResponsesEmulatorJson.TryGetString(conversation, out string? text) && !string.IsNullOrEmpty(text))
        {
            return new JsonObject { ["id"] = text };
        }

        return null;
    }

    private sealed record ResolvedContinuation(
        JsonObject? PreviousResponse,
        JsonObject? Conversation,
        string? SourceResponseId);

}
