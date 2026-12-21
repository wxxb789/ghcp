using System.Globalization;

namespace Ghcp.Kernel.JsonRewrite;

internal static class JsonRewriteProducers
{
    public static JsonRewriteNode Produce(
        JsonSubtreeProducer producer,
        JsonRewriteNode node,
        JsonRewriteNode? parent,
        RequestFacts? facts,
        string concretePath) =>
        ProduceCore(
            producer,
            node,
            IsAssistantWithToolCalls(parent),
            JsonRewriteMessagesProducers.IsToolResultBlock(parent),
            parent,
            facts,
            concretePath);

    internal static JsonRewriteNode Produce(
        JsonSubtreeProducer producer,
        JsonRewriteNode node,
        bool parentAssistantWithToolCalls,
        RequestFacts? facts,
        string concretePath,
        bool parentIsToolResultBlock = false) =>
        IsMessagesProducer(producer)
            ? JsonRewriteMessagesProducers.Produce(producer, node, parent: null, parentIsToolResultBlock, facts)
            : producer == JsonSubtreeProducer.ResponsesToolNormalize
                ? JsonRewriteResponsesProducers.NormalizeTool(node, facts)
                : ProduceChat(producer, node, parentAssistantWithToolCalls, facts, concretePath);

    private static bool IsMessagesProducer(JsonSubtreeProducer producer) =>
        producer is JsonSubtreeProducer.MessagesOutputFormatToOutputConfig
            or JsonSubtreeProducer.MessagesThinkingToAdaptive
            or JsonSubtreeProducer.MessagesSearchResultFlatten;

    private static JsonRewriteNode ProduceCore(
        JsonSubtreeProducer producer,
        JsonRewriteNode node,
        bool parentAssistantWithToolCalls,
        bool parentIsToolResultBlock,
        JsonRewriteNode? parent,
        RequestFacts? facts,
        string concretePath) =>
        IsMessagesProducer(producer)
            ? JsonRewriteMessagesProducers.Produce(producer, node, parent, parentIsToolResultBlock, facts)
            : producer == JsonSubtreeProducer.ResponsesToolNormalize
                ? JsonRewriteResponsesProducers.NormalizeTool(node, facts)
                : ProduceChat(producer, node, parentAssistantWithToolCalls, facts, concretePath);

    private static JsonRewriteNode ProduceChat(
        JsonSubtreeProducer producer,
        JsonRewriteNode node,
        bool parentAssistantWithToolCalls,
        RequestFacts? facts,
        string concretePath) =>
        producer switch
        {
            JsonSubtreeProducer.ChatMessageContentNormalize => ChatMessageContentNormalize(node, parentAssistantWithToolCalls),
            JsonSubtreeProducer.ChatStopToArray => ChatStopToArray(node),
            JsonSubtreeProducer.ChatToolChoiceNormalize => ChatToolChoiceNormalize(node),
            JsonSubtreeProducer.ChatToolNormalize => ChatToolNormalize(node),
            JsonSubtreeProducer.ChatLegacyFunctionsToTools => ChatLegacyFunctionsToTools(node),
            JsonSubtreeProducer.ChatLegacyFunctionCallToToolChoice => ChatLegacyFunctionCallToToolChoice(node),
            JsonSubtreeProducer.ChatLegacyFunctionMessage => ChatLegacyFunctionMessage(node, facts, concretePath),
            _ => throw new NotSupportedException($"The subtree producer '{producer}' has no implementation."),
        };

    private static JsonRewriteNode ChatMessageContentNormalize(JsonRewriteNode node, bool assistantWithToolCalls)
    {
        switch (node.Kind)
        {
            case JsonRewriteNodeKind.Null:
                return node;
            case JsonRewriteNodeKind.StringValue:
                if (assistantWithToolCalls
                    && node.TryGetString(out string? text)
                    && string.IsNullOrEmpty(text))
                {
                    return JsonRewriteNode.NewRaw("null");
                }

                return node;
            case JsonRewriteNodeKind.Array:
                {
                    List<JsonRewriteNode> kept = [];
                    foreach (JsonRewriteNode part in node.Elements!)
                    {
                        if (IsEmptyTextPart(part))
                        {
                            continue;
                        }

                        kept.Add(part);
                    }

                    if (kept.Count == 0)
                    {
                        if (assistantWithToolCalls)
                        {
                            return JsonRewriteNode.NewRaw("null");
                        }

                        return node.Elements!.Count == 0 ? node : JsonRewriteNode.NewArray([]);
                    }

                    bool allText = kept.TrueForAll(IsTextPart);
                    if (allText && kept.Count == 1)
                    {
                        return kept[0].FindProperty("text") ?? JsonRewriteNode.NewString(string.Empty);
                    }

                    List<JsonRewriteNode> projected = [];
                    foreach (JsonRewriteNode part in kept)
                    {
                        projected.Add(ProjectContentPart(part));
                    }

                    return JsonRewriteNode.NewArray(projected);
                }

            default:
                return node;
        }
    }

    private static bool IsAssistantWithToolCalls(JsonRewriteNode? parent)
    {
        if (parent is null || parent.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return false;
        }

        JsonRewriteNode? role = parent.FindProperty("role");
        if (role is null || !role.TryGetString(out string? roleText) || !string.Equals(roleText, "assistant", StringComparison.Ordinal))
        {
            return false;
        }

        JsonRewriteNode? toolCalls = parent.FindProperty("tool_calls");
        return toolCalls is { Kind: JsonRewriteNodeKind.Array, Elements.Count: > 0 };
    }

    private static bool IsTextPart(JsonRewriteNode part)
    {
        if (part.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return false;
        }

        JsonRewriteNode? type = part.FindProperty("type");
        return type is not null && type.TryGetString(out string? typeText) && string.Equals(typeText, "text", StringComparison.Ordinal);
    }

    private static bool IsEmptyTextPart(JsonRewriteNode part)
    {
        if (!IsTextPart(part))
        {
            return false;
        }

        JsonRewriteNode? text = part.FindProperty("text");
        return text is not null && text.TryGetString(out string? value) && string.IsNullOrEmpty(value);
    }

    private static JsonRewriteNode ProjectContentPart(JsonRewriteNode part)
    {
        if (part.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return part;
        }

        if (IsTextPart(part))
        {
            return JsonRewriteNode.NewObject(
            [
                new JsonRewriteProperty("type", JsonRewriteNode.NewString("text")),
                new JsonRewriteProperty("text", part.FindProperty("text") ?? JsonRewriteNode.NewString(string.Empty)),
            ]);
        }

        JsonRewriteNode? imageUrl = part.FindProperty("image_url");
        if (imageUrl is null || imageUrl.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return part;
        }

        List<JsonRewriteProperty> imageProperties = [];
        if (imageUrl.FindProperty("url") is { } url)
        {
            imageProperties.Add(new JsonRewriteProperty("url", url));
        }

        if (imageUrl.FindProperty("detail") is { } detail)
        {
            imageProperties.Add(new JsonRewriteProperty("detail", detail));
        }

        return JsonRewriteNode.NewObject(
        [
            new JsonRewriteProperty("type", JsonRewriteNode.NewString("image_url")),
            new JsonRewriteProperty("image_url", JsonRewriteNode.NewObject(imageProperties)),
        ]);
    }

    private static JsonRewriteNode ChatStopToArray(JsonRewriteNode node) =>
        node.Kind == JsonRewriteNodeKind.StringValue ? JsonRewriteNode.NewArray([node]) : node;

    private static JsonRewriteNode ChatToolChoiceNormalize(JsonRewriteNode node)
    {
        if (node.Kind == JsonRewriteNodeKind.StringValue)
        {
            if (node.TryGetString(out string? text)
                && (string.Equals(text, "none", StringComparison.Ordinal)
                    || string.Equals(text, "auto", StringComparison.Ordinal)
                    || string.Equals(text, "required", StringComparison.Ordinal)))
            {
                return node;
            }

            return JsonRewriteNode.NewString("auto");
        }

        if (node.Kind == JsonRewriteNodeKind.ObjectValue
            && node.FindProperty("function") is { Kind: JsonRewriteNodeKind.ObjectValue } function
            && function.FindProperty("name") is { } name)
        {
            return JsonRewriteNode.NewObject(
            [
                new JsonRewriteProperty("type", JsonRewriteNode.NewString("function")),
                new JsonRewriteProperty(
                    "function",
                    JsonRewriteNode.NewObject([new JsonRewriteProperty("name", name)])),
            ]);
        }

        return node;
    }

    private static JsonRewriteNode ChatToolNormalize(JsonRewriteNode node)
    {
        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return node;
        }

        JsonRewriteNode? function = node.FindProperty("function");
        if (function is null || function.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return node;
        }

        List<JsonRewriteProperty> functionProperties = [];
        if (function.FindProperty("name") is { } name)
        {
            functionProperties.Add(new JsonRewriteProperty("name", name));
        }

        if (function.FindProperty("description") is { } description)
        {
            functionProperties.Add(new JsonRewriteProperty("description", description));
        }

        if (function.FindProperty("parameters") is { } parameters)
        {
            functionProperties.Add(new JsonRewriteProperty("parameters", parameters));
        }

        return JsonRewriteNode.NewObject(
        [
            new JsonRewriteProperty("type", JsonRewriteNode.NewString("function")),
            new JsonRewriteProperty("function", JsonRewriteNode.NewObject(functionProperties)),
        ]);
    }

    private static JsonRewriteNode ChatLegacyFunctionsToTools(JsonRewriteNode node)
    {
        if (node.Kind != JsonRewriteNodeKind.Array)
        {
            return node;
        }

        List<JsonRewriteNode> tools = [];
        foreach (JsonRewriteNode element in node.Elements!)
        {
            if (element.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                tools.Add(element);
                continue;
            }

            List<JsonRewriteProperty> functionProperties = [];
            if (element.FindProperty("name") is { } name)
            {
                functionProperties.Add(new JsonRewriteProperty("name", name));
            }

            if (element.FindProperty("description") is { } description)
            {
                functionProperties.Add(new JsonRewriteProperty("description", description));
            }

            if (element.FindProperty("parameters") is { } parameters)
            {
                functionProperties.Add(new JsonRewriteProperty("parameters", parameters));
            }

            tools.Add(JsonRewriteNode.NewObject(
            [
                new JsonRewriteProperty("type", JsonRewriteNode.NewString("function")),
                new JsonRewriteProperty("function", JsonRewriteNode.NewObject(functionProperties)),
            ]));
        }

        return JsonRewriteNode.NewArray(tools);
    }

    private static JsonRewriteNode ChatLegacyFunctionCallToToolChoice(JsonRewriteNode node)
    {
        if (node.Kind == JsonRewriteNodeKind.StringValue)
        {
            if (node.TryGetString(out string? text)
                && (string.Equals(text, "none", StringComparison.Ordinal) || string.Equals(text, "auto", StringComparison.Ordinal)))
            {
                return node;
            }

            return JsonRewriteNode.NewString("auto");
        }

        if (node.Kind == JsonRewriteNodeKind.ObjectValue && node.FindProperty("name") is { } name)
        {
            return JsonRewriteNode.NewObject(
            [
                new JsonRewriteProperty("type", JsonRewriteNode.NewString("function")),
                new JsonRewriteProperty(
                    "function",
                    JsonRewriteNode.NewObject([new JsonRewriteProperty("name", name)])),
            ]);
        }

        return node;
    }

    private static JsonRewriteNode ChatLegacyFunctionMessage(JsonRewriteNode node, RequestFacts? facts, string concretePath)
    {
        string? callId = facts?.GetValue(concretePath, "call_id");
        string? legacyKind = facts?.GetValue(concretePath, "legacy_kind");
        if (callId is null || legacyKind is null || node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return node;
        }

        if (string.Equals(legacyKind, "function", StringComparison.Ordinal))
        {
            List<JsonRewriteProperty> messageProperties =
            [
                new JsonRewriteProperty("role", JsonRewriteNode.NewString("tool")),
                new JsonRewriteProperty("tool_call_id", JsonRewriteNode.NewString(callId)),
            ];

            if (node.FindProperty("content") is { } content)
            {
                messageProperties.Add(new JsonRewriteProperty("content", content));
            }

            return JsonRewriteNode.NewObject(messageProperties);
        }

        JsonRewriteNode? functionCall = node.FindProperty("function_call");
        List<JsonRewriteProperty> assistantProperties = [];
        JsonRewriteNode? existingCalls = node.FindProperty("tool_calls");
        bool hasCurrentToolCalls = existingCalls is { Kind: JsonRewriteNodeKind.Array, Elements.Count: > 0 };

        foreach (JsonRewriteProperty property in node.Properties!)
        {
            if (string.Equals(property.Name, "function_call", StringComparison.Ordinal))
            {
                continue;
            }

            if (string.Equals(property.Name, "tool_calls", StringComparison.Ordinal))
            {
                continue;
            }

            assistantProperties.Add(new JsonRewriteProperty(property.Name, property.Value));
        }

        if (hasCurrentToolCalls)
        {
            assistantProperties.Add(new JsonRewriteProperty("tool_calls", existingCalls!));
            return JsonRewriteNode.NewObject(assistantProperties);
        }

        if (functionCall is { Kind: JsonRewriteNodeKind.ObjectValue })
        {
            JsonRewriteNode? name = functionCall.FindProperty("name");
            JsonRewriteNode? arguments = functionCall.FindProperty("arguments");
            var functionProperties = new List<JsonRewriteProperty>();
            if (name is not null)
            {
                functionProperties.Add(new JsonRewriteProperty("name", name));
            }

            if (arguments is not null)
            {
                functionProperties.Add(new JsonRewriteProperty("arguments", arguments));
            }

            JsonRewriteNode toolCall = JsonRewriteNode.NewObject(
            [
                new JsonRewriteProperty("id", JsonRewriteNode.NewString(callId)),
                new JsonRewriteProperty("type", JsonRewriteNode.NewString("function")),
                new JsonRewriteProperty("function", JsonRewriteNode.NewObject(functionProperties)),
            ]);
            assistantProperties.Add(new JsonRewriteProperty("tool_calls", JsonRewriteNode.NewArray([toolCall])));
        }

        return JsonRewriteNode.NewObject(assistantProperties);
    }

    public static JsonRewriteNode? RewriteString(JsonRewriteNode node, JsonStringTransform transform)
    {
        if (transform != JsonStringTransform.SubagentMarkerStrip)
        {
            throw new NotSupportedException($"The string transform '{transform}' has no implementation.");
        }

        if (node.Kind != JsonRewriteNodeKind.StringValue)
        {
            return null;
        }

        if (!node.TryGetString(out string? text) || text is null)
        {
            return null;
        }

        string stripped = SubagentMarkerText.Strip(text, out SubagentMarkerPayload? marker);
        if (marker is null || string.Equals(stripped, text, StringComparison.Ordinal))
        {
            return null;
        }

        return JsonRewriteNode.NewString(stripped);
    }

    public static JsonRewriteNode? ClampNumber(JsonRewriteNode node, double? minimum, double? maximum)
    {
        if (node.Kind != JsonRewriteNodeKind.Number || !node.TryGetNumber(out double value))
        {
            return null;
        }

        double clamped = value;
        if (minimum is { } min && clamped < min)
        {
            clamped = min;
        }

        if (maximum is { } max && clamped > max)
        {
            clamped = max;
        }

        if (clamped == value)
        {
            return null;
        }

        string text = clamped == Math.Truncate(clamped) && Math.Abs(clamped) < 1e21
            ? clamped.ToString("0", CultureInfo.InvariantCulture)
            : clamped.ToString("R", CultureInfo.InvariantCulture);
        return JsonRewriteNode.NewRaw(text);
    }
}
