namespace Ghcp.Kernel.JsonRewrite;

/// <summary>
/// Removal predicate dispatch shared by the DOM walker and (through its raw mirror) the streaming
/// rewriter. Unimplemented members throw, never silently no-op.
/// </summary>
internal static class JsonRewritePredicates
{
    // Predicates whose scan result is recorded in RequestFacts.MarkPath/MarkArrayElementRemoved.
    // Starts empty: a member joins it in the PR that adds its MarkPath caller.
    private static readonly HashSet<JsonPatchPredicate> FactsMarked = [];

    public static bool IsFactsMarked(JsonPatchPredicate predicate) => FactsMarked.Contains(predicate);

    public static NotSupportedException Unsupported(JsonPatchPredicate predicate) =>
        new($"The patch predicate '{predicate}' has no implementation.");

    public static bool ShouldRemoveProperty(
        JsonRewriteNode parent,
        JsonRewriteProperty property,
        JsonPatchPredicate predicate,
        string concretePath,
        RequestFacts? facts)
    {
        switch (predicate)
        {
            case JsonPatchPredicate.None:
                return true;
            case JsonPatchPredicate.Null:
                return property.Value.Kind == JsonRewriteNodeKind.Null;
            case JsonPatchPredicate.Falsy:
                return property.Value.IsJsFalsy();
            case JsonPatchPredicate.CurrentSpellingPresent:
                return CurrentSpellingPresent(parent, property.Name);
            case JsonPatchPredicate.ChatEmptyToolCalls:
                return property.Value is { Kind: JsonRewriteNodeKind.Array, Elements.Count: 0 };
            case JsonPatchPredicate.ChatDeltaRoleDropped:
                return property.Value.IsNullOrFalsyStringOrDeveloper();
            case JsonPatchPredicate.SubagentMarkerEmptied:
                return IsMarkerEmptiedSystemProperty(property.Value);
            default:
                if (IsFactsMarked(predicate))
                {
                    return facts is not null && facts.IsPathMarked(concretePath, predicate);
                }

                throw Unsupported(predicate);
        }
    }

    public static bool ShouldRemoveElement(JsonRewriteNode element, JsonPatchPredicate predicate)
    {
        switch (predicate)
        {
            case JsonPatchPredicate.None:
                return true;
            case JsonPatchPredicate.Null:
                return element.Kind == JsonRewriteNodeKind.Null;
            case JsonPatchPredicate.Falsy:
                return element.IsJsFalsy();
            case JsonPatchPredicate.ChatDeltaRoleDropped:
                return element.IsNullOrFalsyStringOrDeveloper();
            case JsonPatchPredicate.SubagentMarkerEmptied:
                return IsMarkerEmptiedMessage(element);
            case JsonPatchPredicate.MessagesPlaceholderThinking:
                return JsonRewriteMessagesPredicates.IsPlaceholderThinking(element);
            default:
                throw Unsupported(predicate);
        }
    }

    public static bool EvaluateArrayPredicate(
        JsonPatchPredicate predicate,
        JsonRewriteNode element,
        List<JsonPathSegment> path)
    {
        if (predicate == JsonPatchPredicate.MessagesPlaceholderThinking)
        {
            return JsonRewriteMessagesPredicates.IsPlaceholderThinking(element);
        }

        if (predicate != JsonPatchPredicate.SubagentMarkerEmptied)
        {
            throw Unsupported(predicate);
        }

        if (path.Count == 0 || path[^1].IsArray)
        {
            return false;
        }

        string arrayName = path[^1].Property!;
        if (string.Equals(arrayName, "content", StringComparison.Ordinal)
            || string.Equals(arrayName, "system", StringComparison.Ordinal))
        {
            return IsEmptyTextPart(element);
        }

        if (string.Equals(arrayName, "messages", StringComparison.Ordinal))
        {
            return IsMarkerEmptiedMessage(element);
        }

        return false;
    }

    public static bool CurrentSpellingPresent(JsonRewriteNode parent, string propertyName)
    {
        if (string.Equals(propertyName, "output_format", StringComparison.Ordinal))
        {
            JsonRewriteNode? outputConfig = parent.FindProperty("output_config");
            if (outputConfig is not { Kind: JsonRewriteNodeKind.ObjectValue })
            {
                return false;
            }

            JsonRewriteNode? format = outputConfig.FindProperty("format");
            return format is not null && format.Kind != JsonRewriteNodeKind.Null;
        }

        string? current = propertyName switch
        {
            "max_tokens" => "max_completion_tokens",
            "functions" => "tools",
            "function_call" => "tool_choice",
            "generate_summary" => "summary",
            _ => null,
        };

        if (current is null)
        {
            return false;
        }

        JsonRewriteNode? currentValue = parent.FindProperty(current);
        return currentValue is not null && currentValue.Kind != JsonRewriteNodeKind.Null;
    }

    public static bool IsEmptyTextPart(JsonRewriteNode part)
    {
        if (part.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return false;
        }

        JsonRewriteNode? type = part.FindProperty("type");
        if (type is null || !type.TryGetString(out string? typeText) || !string.Equals(typeText, "text", StringComparison.Ordinal))
        {
            return false;
        }

        JsonRewriteNode? text = part.FindProperty("text");
        return text is not null && text.TryGetString(out string? value) && string.IsNullOrEmpty(value);
    }

    public static bool IsMarkerEmptiedMessage(JsonRewriteNode message)
    {
        if (message.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return false;
        }

        JsonRewriteNode? toolCalls = message.FindProperty("tool_calls");
        if (toolCalls is { Kind: JsonRewriteNodeKind.Array, Elements.Count: > 0 })
        {
            return false;
        }

        JsonRewriteNode? roleNode = message.FindProperty("role");
        string? role = roleNode is not null && roleNode.TryGetString(out string? roleText) ? roleText : null;
        JsonRewriteNode? content = message.FindProperty("content");
        if (content is null)
        {
            return false;
        }

        return content.Kind switch
        {
            JsonRewriteNodeKind.Null => string.Equals(role, "user", StringComparison.Ordinal),
            JsonRewriteNodeKind.StringValue => content.TryGetString(out string? text) && string.IsNullOrEmpty(text),
            JsonRewriteNodeKind.Array => IsEmptiedContentArray(content),
            _ => false,
        };
    }

    public static bool IsMarkerEmptiedSystemProperty(JsonRewriteNode value) =>
        value.Kind switch
        {
            JsonRewriteNodeKind.StringValue => value.TryGetString(out string? text) && string.IsNullOrEmpty(text),
            JsonRewriteNodeKind.Array => IsEmptiedContentArray(value),
            _ => false,
        };

    public static bool IsEmptiedContentArray(JsonRewriteNode content)
    {
        if (content.Elements!.Count == 0)
        {
            return true;
        }

        foreach (JsonRewriteNode element in content.Elements)
        {
            if (!IsEmptyTextPart(element))
            {
                return false;
            }
        }

        return true;
    }

    public static bool EvaluateProjectWhen(JsonPatchPredicate when, JsonRewriteNode node) =>
        when switch
        {
            JsonPatchPredicate.None => true,
            JsonPatchPredicate.MessagesCacheControlExtraKeys => JsonRewriteMessagesPredicates.HasCacheControlExtraKeys(node),
            _ => throw Unsupported(when),
        };
}
