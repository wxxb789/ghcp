namespace Ghcp.Kernel.JsonRewrite;

/// <summary>
/// Removal predicate dispatch shared by the DOM walker and (through its raw mirror) the streaming
/// rewriter. Unimplemented members throw, never silently no-op.
/// </summary>
internal static class JsonRewritePredicates
{
    // Predicates whose scan result is recorded in RequestFacts.MarkPath.
    // A member joins it in the PR that adds its MarkPath caller.
    private static readonly HashSet<JsonPatchPredicate> FactsMarked =
    [
        JsonPatchPredicate.ResponsesMarkerString,
        JsonPatchPredicate.ResponsesBeforeLatestCompaction,
    ];

    public static bool IsFactsMarked(JsonPatchPredicate predicate) => FactsMarked.Contains(predicate);

    /// <summary>
    /// A facts-marked predicate on an array element: the scan recorded the removed indices per array
    /// path, so a path without marks removes nothing. Both executors decide through this method.
    /// </summary>
    public static bool EvaluateFactsMarkedArrayElement(
        RequestFacts? facts,
        string concretePath,
        JsonPatchPredicate predicate,
        int originalIndex) =>
        facts is not null && facts.IsArrayElementRemoved(concretePath, predicate, originalIndex);

    public static NotSupportedException Unsupported(JsonPatchPredicate predicate) =>
        new($"The patch predicate '{predicate}' has no implementation.");

    public static bool EvaluateReplaceWhen(JsonPatchPredicate when, RequestFacts? facts, int originalIndex) =>
        when switch
        {
            JsonPatchPredicate.None => true,
            JsonPatchPredicate.ResponsesToolNeedsNormalization =>
                facts?.ResponsesToolNormalization is { } marks
                && (uint)originalIndex < (uint)marks.Length
                && marks[originalIndex],
            _ => throw Unsupported(when),
        };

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
            case JsonPatchPredicate.ResponsesMessagePhase:
                return IsResponsesMessagePhaseProperty(parent, property);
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
        List<JsonPathSegment> path,
        JsonRewriteNode? parent = null)
    {
        if (predicate != JsonPatchPredicate.SubagentMarkerEmptied)
        {
            return ShouldRemoveElement(element, predicate);
        }

        // The array arm is path-aware: it also covers the Responses `input`/`content` shapes and the
        // Messages `content`/`system`/`messages` shapes, which ShouldRemoveElement does not see.
        if (path.Count == 0 || path[^1].IsArray)
        {
            return false;
        }

        string arrayName = path[^1].Property!;
        if (string.Equals(arrayName, "input", StringComparison.Ordinal))
        {
            return IsResponsesMarkerEmptiedItem(element);
        }

        if (string.Equals(arrayName, "content", StringComparison.Ordinal) && IsInsideInputPath(path))
        {
            if (parent is not null
                && (parent.Kind != JsonRewriteNodeKind.ObjectValue || GetString(parent, "type") != "message"))
            {
                return false;
            }

            return IsEmptyResponsesTextPart(element);
        }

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

    public static bool IsResponsesMessagePhaseProperty(JsonRewriteNode parent, JsonRewriteProperty property)
    {
        if (!string.Equals(property.Name, "phase", StringComparison.Ordinal)
            || parent.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return false;
        }

        JsonRewriteNode? type = parent.FindProperty("type");
        if (type is null)
        {
            return true;
        }

        return type.Kind == JsonRewriteNodeKind.StringValue
            && type.TryGetString(out string? text)
            && string.Equals(text, "message", StringComparison.Ordinal);
    }

    public static bool IsResponsesMarkerEmptiedItem(JsonRewriteNode item)
    {
        if (item.Kind != JsonRewriteNodeKind.ObjectValue || !IsResponsesMessageItem(item))
        {
            return false;
        }

        JsonRewriteNode? content = item.FindProperty("content");
        if (content is null)
        {
            return false;
        }

        return content.Kind switch
        {
            JsonRewriteNodeKind.StringValue => content.TryGetString(out string? text) && string.IsNullOrEmpty(text),
            JsonRewriteNodeKind.Array => IsResponsesEmptiedContentArray(content),
            _ => false,
        };
    }

    public static bool IsEmptyResponsesTextPart(JsonRewriteNode part)
    {
        if (part.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return false;
        }

        JsonRewriteNode? type = part.FindProperty("type");
        if (type is null
            || !type.TryGetString(out string? typeText)
            || (typeText is not ("input_text" or "output_text")))
        {
            return false;
        }

        JsonRewriteNode? text = part.FindProperty("text");
        return text is not null
            && text.Kind == JsonRewriteNodeKind.StringValue
            && text.TryGetString(out string? value)
            && string.IsNullOrEmpty(value);
    }

    public static HashSet<string> CollectResponsesFunctionCallIds(IEnumerable<JsonRewriteNode> items)
    {
        var callIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonRewriteNode item in items)
        {
            if (item.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                continue;
            }

            if (GetString(item, "type") == "function_call" && GetString(item, "call_id") is { } callId)
            {
                callIds.Add(callId);
            }
        }

        return callIds;
    }

    public static bool IsUnresolvableResponsesItem(JsonRewriteNode item, HashSet<string> callIds)
    {
        if (item.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return false;
        }

        string? type = GetString(item, "type");
        if (type == "item_reference")
        {
            return true;
        }

        return type == "function_call_output"
            && GetString(item, "call_id") is { } callId
            && !callIds.Contains(callId);
    }

    private static bool IsResponsesMessageItem(JsonRewriteNode item) =>
        GetString(item, "type") == "message";

    private static bool IsResponsesEmptiedContentArray(JsonRewriteNode content)
    {
        if (content.Elements!.Count == 0)
        {
            return true;
        }

        foreach (JsonRewriteNode part in content.Elements!)
        {
            if (!IsEmptyResponsesTextPart(part))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsInsideInputPath(List<JsonPathSegment> path)
    {
        return path.Count >= 3
            && !path[^3].IsArray
            && string.Equals(path[^3].Property, "input", StringComparison.Ordinal)
            && path[^2].IsArray
            && !path[^1].IsArray
            && string.Equals(path[^1].Property, "content", StringComparison.Ordinal);
    }

    private static string? GetString(JsonRewriteNode node, string property) =>
        node.FindProperty(property) is { Kind: JsonRewriteNodeKind.StringValue } value
        && value.TryGetString(out string? text)
            ? text
            : null;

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
