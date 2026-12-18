namespace Ghcp.Kernel.JsonRewrite;

internal static class JsonRewriteEngine
{
    public static JsonRewriteNode Apply(
        JsonRewriteNode root,
        IReadOnlyList<JsonRewriteOp> ops,
        RequestFacts? facts,
        Dictionary<string, string>? headers)
    {
        JsonRewriteNode current = root;
        foreach (JsonRewriteOp op in ops)
        {
            switch (op.Kind)
            {
                case JsonRewriteOpKind.HeaderSet:
                    if (headers is not null)
                    {
                        headers[op.HeaderName!] = op.HeaderValue!;
                    }

                    break;
                case JsonRewriteOpKind.HeaderRemove:
                    headers?.Remove(op.HeaderName!);
                    break;
                default:
                    JsonRewriteNode before = current;
                    current = ApplyDocumentOp(current, op, facts);
                    if (!ReferenceEquals(before, current))
                    {
                        current.Modified = true;
                    }

                    break;
            }
        }

        return current;
    }

    private static Dictionary<string, string>? CreateHeaders(IReadOnlyDictionary<string, string>? headers) =>
        headers is null ? null : new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase);

    public static Dictionary<string, string>? CopyHeaders(IReadOnlyDictionary<string, string>? headers) =>
        CreateHeaders(headers);

    private static JsonRewriteNode ApplyDocumentOp(JsonRewriteNode root, JsonRewriteOp op, RequestFacts? facts)
    {
        var path = new List<JsonPathSegment>(op.Path.Segments.Length);
        switch (op.Kind)
        {
            case JsonRewriteOpKind.SetAtPath:
                return ApplySet(root, op, op.Path.Segments, 0, path, facts, out _);
            case JsonRewriteOpKind.RemoveAtPath:
                return ApplyRemove(root, op, op.Path.Segments, 0, path, facts, out _);
            case JsonRewriteOpKind.RenameKey:
                return ApplyRename(root, op, op.Path.Segments, 0, path, out _);
            default:
                return WalkValue(root, op, op.Path.Segments, 0, path, facts, null, null, out _);
        }
    }

    private static JsonRewriteNode WalkValue(
        JsonRewriteNode node,
        JsonRewriteOp op,
        JsonPathSegment[] segments,
        int depth,
        List<JsonPathSegment> path,
        RequestFacts? facts,
        JsonRewriteNode? parent,
        string? propertyName,
        out bool changed)
    {
        if (depth == segments.Length)
        {
            return ApplyValueAtTarget(node, op, path, facts, parent, propertyName, out changed);
        }

        JsonPathSegment segment = segments[depth];
        if (!segment.IsArray)
        {
            if (node.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                changed = false;
                return node;
            }

            JsonRewriteProperty? property = node.FindPropertyEntry(segment.Property!);
            if (property is null)
            {
                changed = false;
                return node;
            }

            path.Add(JsonPathSegment.ForProperty(property.Name));
            JsonRewriteNode updated = WalkValue(property.Value, op, segments, depth + 1, path, facts, node, property.Name, out bool childChanged);
            path.RemoveAt(path.Count - 1);
            if (childChanged)
            {
                property.Value = updated;
                node.Modified = true;
            }

            changed = childChanged;
            return node;
        }

        if (node.Kind != JsonRewriteNodeKind.Array)
        {
            changed = false;
            return node;
        }

        if (segment.IsWildcard)
        {
            bool any = false;
            for (int index = 0; index < node.Elements!.Count; index++)
            {
                path.Add(JsonPathSegment.ForIndex(index));
                JsonRewriteNode updated = WalkValue(node.Elements[index], op, segments, depth + 1, path, facts, node, null, out bool childChanged);
                path.RemoveAt(path.Count - 1);
                if (childChanged)
                {
                    node.Elements[index] = updated;
                    any = true;
                }
            }

            if (any)
            {
                node.Modified = true;
            }

            changed = any;
            return node;
        }

        if (segment.Index < 0 || segment.Index >= node.Elements!.Count)
        {
            changed = false;
            return node;
        }

        path.Add(JsonPathSegment.ForIndex(segment.Index));
        JsonRewriteNode element = WalkValue(node.Elements[segment.Index], op, segments, depth + 1, path, facts, node, null, out bool elementChanged);
        path.RemoveAt(path.Count - 1);
        if (elementChanged)
        {
            node.Elements[segment.Index] = element;
            node.Modified = true;
        }

        changed = elementChanged;
        return node;
    }

    private static JsonRewriteNode ApplyValueAtTarget(
        JsonRewriteNode node,
        JsonRewriteOp op,
        List<JsonPathSegment> path,
        RequestFacts? facts,
        JsonRewriteNode? parent,
        string? propertyName,
        out bool changed)
    {
        switch (op.Kind)
        {
            case JsonRewriteOpKind.ProjectObject:
                return ApplyProject(node, op.AllowedKeys!, out changed);
            case JsonRewriteOpKind.ReplaceSubtree:
                {
                    string concretePath = JsonPath.Format(path);
                    JsonRewriteNode produced = JsonRewriteProducers.Produce(op.Producer, node, parent, facts, concretePath);
                    changed = !ReferenceEquals(produced, node);
                    return produced;
                }

            case JsonRewriteOpKind.RewriteString:
                {
                    JsonRewriteNode? rewritten = JsonRewriteProducers.RewriteString(node, op.Transform);
                    changed = rewritten is not null;
                    return rewritten ?? node;
                }

            case JsonRewriteOpKind.ClampNumber:
                {
                    JsonRewriteNode? clamped = JsonRewriteProducers.ClampNumber(node, op.Minimum, op.Maximum);
                    changed = clamped is not null;
                    return clamped ?? node;
                }

            case JsonRewriteOpKind.RemoveArrayElementsWhere:
                return ApplyRemoveArrayElements(node, op, path, facts, out changed);
            default:
                changed = false;
                return node;
        }
    }

    private static JsonRewriteNode ApplyProject(JsonRewriteNode node, string[] allowedKeys, out bool changed)
    {
        if (node.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            changed = true;
            return JsonRewriteNode.NewRaw("{}");
        }

        bool removed = false;
        List<JsonRewriteProperty> properties = node.Properties!;
        for (int index = properties.Count - 1; index >= 0; index--)
        {
            if (Array.IndexOf(allowedKeys, properties[index].Name) < 0)
            {
                properties.RemoveAt(index);
                removed = true;
            }
        }

        if (removed)
        {
            node.Modified = true;
        }

        changed = removed;
        return node;
    }

    private static JsonRewriteNode ApplyRemoveArrayElements(
        JsonRewriteNode node,
        JsonRewriteOp op,
        List<JsonPathSegment> path,
        RequestFacts? facts,
        out bool changed)
    {
        if (node.Kind != JsonRewriteNodeKind.Array)
        {
            changed = false;
            return node;
        }

        string concretePath = JsonPath.Format(path);
        bool useFacts = facts is not null && facts.HasArrayRemovalMarks(concretePath, op.Predicate);
        List<JsonRewriteNode> kept = [];
        bool removed = false;
        for (int index = 0; index < node.Elements!.Count; index++)
        {
            JsonRewriteNode element = node.Elements[index];
            bool remove = useFacts
                ? facts!.IsArrayElementRemoved(concretePath, op.Predicate, index)
                : EvaluateArrayPredicate(op.Predicate, element, path);
            if (remove)
            {
                removed = true;
            }
            else
            {
                kept.Add(element);
            }
        }

        if (removed)
        {
            node.Elements = kept;
            node.Modified = true;
        }

        changed = removed;
        return node;
    }

    private static bool EvaluateArrayPredicate(JsonPatchPredicate predicate, JsonRewriteNode element, List<JsonPathSegment> path)
    {
        if (predicate != JsonPatchPredicate.SubagentMarkerEmptied)
        {
            return false;
        }

        if (path.Count == 0 || path[^1].IsArray)
        {
            return false;
        }

        string arrayName = path[^1].Property!;
        if (string.Equals(arrayName, "content", StringComparison.Ordinal))
        {
            return IsEmptyTextPart(element);
        }

        if (string.Equals(arrayName, "messages", StringComparison.Ordinal))
        {
            return IsMarkerEmptiedMessage(element);
        }

        return false;
    }

    internal static bool IsEmptyTextPart(JsonRewriteNode part)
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

    internal static bool IsMarkerEmptiedMessage(JsonRewriteNode message)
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

    private static bool IsEmptiedContentArray(JsonRewriteNode content)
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

            if (element.Kind == JsonRewriteNodeKind.ObjectValue)
            {
                JsonRewriteNode? type = element.FindProperty("type");
                if (type is null || !type.TryGetString(out string? typeText) || !string.Equals(typeText, "text", StringComparison.Ordinal))
                {
                    return false;
                }
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    private static JsonRewriteNode ApplySet(
        JsonRewriteNode node,
        JsonRewriteOp op,
        JsonPathSegment[] segments,
        int depth,
        List<JsonPathSegment> path,
        RequestFacts? facts,
        out bool changed)
    {
        if (depth == segments.Length)
        {
            ReadOnlyMemory<byte> encoded = op.Value!.Encoded;
            if (!node.Modified && node.RawSpan().Span.SequenceEqual(encoded.Span))
            {
                changed = false;
                return node;
            }

            changed = true;
            return JsonRewriteNode.FromEncoded(op.Value.Encoded, modified: false);
        }

        JsonPathSegment segment = segments[depth];
        if (!segment.IsArray)
        {
            if (node.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                changed = false;
                return node;
            }

            JsonRewriteProperty? property = node.FindPropertyEntry(segment.Property!);
            if (property is not null)
            {
                path.Add(JsonPathSegment.ForProperty(property.Name));
                JsonRewriteNode updated = ApplySet(property.Value, op, segments, depth + 1, path, facts, out bool childChanged);
                path.RemoveAt(path.Count - 1);
                if (childChanged)
                {
                    property.Value = updated;
                    node.Modified = true;
                }

                changed = childChanged;
                return node;
            }

            JsonRewriteNode? chain = BuildSetChain(segments, depth + 1, op.Value!);
            if (chain is null)
            {
                changed = false;
                return node;
            }

            node.Properties!.Add(new JsonRewriteProperty(segment.Property!, chain));
            node.Modified = true;
            changed = true;
            return node;
        }

        if (node.Kind != JsonRewriteNodeKind.Array)
        {
            changed = false;
            return node;
        }

        if (segment.IsWildcard)
        {
            bool any = false;
            for (int index = 0; index < node.Elements!.Count; index++)
            {
                path.Add(JsonPathSegment.ForIndex(index));
                JsonRewriteNode updated = ApplySet(node.Elements[index], op, segments, depth + 1, path, facts, out bool childChanged);
                path.RemoveAt(path.Count - 1);
                if (childChanged)
                {
                    node.Elements[index] = updated;
                    any = true;
                }
            }

            if (any)
            {
                node.Modified = true;
            }

            changed = any;
            return node;
        }

        if (segment.Index < 0 || segment.Index >= node.Elements!.Count)
        {
            changed = false;
            return node;
        }

        path.Add(JsonPathSegment.ForIndex(segment.Index));
        JsonRewriteNode element = ApplySet(node.Elements[segment.Index], op, segments, depth + 1, path, facts, out bool elementChanged);
        path.RemoveAt(path.Count - 1);
        if (elementChanged)
        {
            node.Elements[segment.Index] = element;
            node.Modified = true;
        }

        changed = elementChanged;
        return node;
    }

    private static JsonRewriteNode? BuildSetChain(JsonPathSegment[] segments, int depth, JsonRewriteValue value)
    {
        if (depth == segments.Length)
        {
            return JsonRewriteNode.FromEncoded(value.Encoded, modified: false);
        }

        JsonPathSegment segment = segments[depth];
        if (segment.IsArray)
        {
            return null;
        }

        JsonRewriteNode? child = BuildSetChain(segments, depth + 1, value);
        if (child is null)
        {
            return null;
        }

        return JsonRewriteNode.NewObject([new JsonRewriteProperty(segment.Property!, child)]);
    }

    private static JsonRewriteNode ApplyRemove(
        JsonRewriteNode node,
        JsonRewriteOp op,
        JsonPathSegment[] segments,
        int depth,
        List<JsonPathSegment> path,
        RequestFacts? facts,
        out bool changed)
    {
        if (depth == segments.Length - 1)
        {
            JsonPathSegment last = segments[depth];
            if (!last.IsArray)
            {
                if (node.Kind != JsonRewriteNodeKind.ObjectValue)
                {
                    changed = false;
                    return node;
                }

                JsonRewriteProperty? property = node.FindPropertyEntry(last.Property!);
                if (property is null)
                {
                    changed = false;
                    return node;
                }

                path.Add(JsonPathSegment.ForProperty(property.Name));
                bool remove = ShouldRemoveProperty(node, property, op.Predicate, path, facts);
                path.RemoveAt(path.Count - 1);
                if (remove)
                {
                    node.Properties!.Remove(property);
                    node.Modified = true;
                }

                changed = remove;
                return node;
            }

            if (node.Kind != JsonRewriteNodeKind.Array)
            {
                changed = false;
                return node;
            }

            bool removed = false;
            if (last.IsWildcard)
            {
                for (int index = node.Elements!.Count - 1; index >= 0; index--)
                {
                    if (ShouldRemoveElement(node.Elements[index], op.Predicate, facts))
                    {
                        node.Elements.RemoveAt(index);
                        removed = true;
                    }
                }
            }
            else if (last.Index >= 0 && last.Index < node.Elements!.Count
                && ShouldRemoveElement(node.Elements[last.Index], op.Predicate, facts))
            {
                node.Elements.RemoveAt(last.Index);
                removed = true;
            }

            if (removed)
            {
                node.Modified = true;
            }

            changed = removed;
            return node;
        }

        JsonPathSegment segment = segments[depth];
        if (!segment.IsArray)
        {
            if (node.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                changed = false;
                return node;
            }

            JsonRewriteProperty? property = node.FindPropertyEntry(segment.Property!);
            if (property is null)
            {
                changed = false;
                return node;
            }

            path.Add(JsonPathSegment.ForProperty(property.Name));
            JsonRewriteNode updated = ApplyRemove(property.Value, op, segments, depth + 1, path, facts, out bool childChanged);
            path.RemoveAt(path.Count - 1);
            if (childChanged)
            {
                property.Value = updated;
                node.Modified = true;
            }

            changed = childChanged;
            return node;
        }

        if (node.Kind != JsonRewriteNodeKind.Array)
        {
            changed = false;
            return node;
        }

        bool any = false;
        if (segment.IsWildcard)
        {
            for (int index = 0; index < node.Elements!.Count; index++)
            {
                path.Add(JsonPathSegment.ForIndex(index));
                JsonRewriteNode updated = ApplyRemove(node.Elements[index], op, segments, depth + 1, path, facts, out bool childChanged);
                path.RemoveAt(path.Count - 1);
                if (childChanged)
                {
                    node.Elements[index] = updated;
                    any = true;
                }
            }
        }
        else if (segment.Index >= 0 && segment.Index < node.Elements!.Count)
        {
            path.Add(JsonPathSegment.ForIndex(segment.Index));
            JsonRewriteNode updated = ApplyRemove(node.Elements[segment.Index], op, segments, depth + 1, path, facts, out bool childChanged);
            path.RemoveAt(path.Count - 1);
            if (childChanged)
            {
                node.Elements[segment.Index] = updated;
                any = true;
            }
        }

        if (any)
        {
            node.Modified = true;
        }

        changed = any;
        return node;
    }

    private static bool ShouldRemoveProperty(
        JsonRewriteNode parent,
        JsonRewriteProperty property,
        JsonPatchPredicate predicate,
        List<JsonPathSegment> path,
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
            default:
                if (facts is null)
                {
                    return false;
                }

                return facts.IsPathMarked(JsonPath.Format(path), predicate);
        }
    }

    private static bool CurrentSpellingPresent(JsonRewriteNode parent, string propertyName)
    {
        string? current = propertyName switch
        {
            "max_tokens" => "max_completion_tokens",
            "functions" => "tools",
            "function_call" => "tool_choice",
            "generate_summary" => "summary",
            "output_format" => "output_config",
            _ => null,
        };

        if (current is null)
        {
            return false;
        }

        JsonRewriteNode? currentValue = parent.FindProperty(current);
        return currentValue is not null && currentValue.Kind != JsonRewriteNodeKind.Null;
    }

    private static bool ShouldRemoveElement(JsonRewriteNode element, JsonPatchPredicate predicate, RequestFacts? facts)
    {
        _ = facts;
        return predicate switch
        {
            JsonPatchPredicate.None => true,
            JsonPatchPredicate.Null => element.Kind == JsonRewriteNodeKind.Null,
            JsonPatchPredicate.ChatDeltaRoleDropped => element.IsNullOrFalsyStringOrDeveloper(),
            JsonPatchPredicate.SubagentMarkerEmptied => IsMarkerEmptiedMessage(element),
            _ => false,
        };
    }

    private static JsonRewriteNode ApplyRename(
        JsonRewriteNode node,
        JsonRewriteOp op,
        JsonPathSegment[] segments,
        int depth,
        List<JsonPathSegment> path,
        out bool changed)
    {
        if (depth == segments.Length - 1)
        {
            JsonPathSegment last = segments[depth];
            if (last.IsArray || node.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                changed = false;
                return node;
            }

            JsonRewriteProperty? property = node.FindPropertyEntry(last.Property!);
            if (property is null)
            {
                changed = false;
                return node;
            }

            string newName = op.NewName!;
            if (string.Equals(property.Name, newName, StringComparison.Ordinal))
            {
                changed = false;
                return node;
            }

            JsonRewriteProperty? target = node.FindPropertyEntry(newName);
            if (target is not null)
            {
                target.Value = property.Value;
                node.Properties!.Remove(property);
            }
            else
            {
                property.Name = newName;
            }

            node.Modified = true;
            changed = true;
            return node;
        }

        JsonPathSegment segment = segments[depth];
        if (!segment.IsArray)
        {
            if (node.Kind != JsonRewriteNodeKind.ObjectValue)
            {
                changed = false;
                return node;
            }

            JsonRewriteProperty? property = node.FindPropertyEntry(segment.Property!);
            if (property is null)
            {
                changed = false;
                return node;
            }

            path.Add(JsonPathSegment.ForProperty(property.Name));
            JsonRewriteNode updated = ApplyRename(property.Value, op, segments, depth + 1, path, out bool childChanged);
            path.RemoveAt(path.Count - 1);
            if (childChanged)
            {
                property.Value = updated;
                node.Modified = true;
            }

            changed = childChanged;
            return node;
        }

        if (node.Kind != JsonRewriteNodeKind.Array)
        {
            changed = false;
            return node;
        }

        bool any = false;
        if (segment.IsWildcard)
        {
            for (int index = 0; index < node.Elements!.Count; index++)
            {
                path.Add(JsonPathSegment.ForIndex(index));
                JsonRewriteNode updated = ApplyRename(node.Elements[index], op, segments, depth + 1, path, out bool childChanged);
                path.RemoveAt(path.Count - 1);
                if (childChanged)
                {
                    node.Elements[index] = updated;
                    any = true;
                }
            }
        }
        else if (segment.Index >= 0 && segment.Index < node.Elements!.Count)
        {
            path.Add(JsonPathSegment.ForIndex(segment.Index));
            JsonRewriteNode updated = ApplyRename(node.Elements[segment.Index], op, segments, depth + 1, path, out bool childChanged);
            path.RemoveAt(path.Count - 1);
            if (childChanged)
            {
                node.Elements[segment.Index] = updated;
                any = true;
            }
        }

        if (any)
        {
            node.Modified = true;
        }

        changed = any;
        return node;
    }
}
