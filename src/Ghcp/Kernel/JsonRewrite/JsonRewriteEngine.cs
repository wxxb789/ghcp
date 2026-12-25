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
            List<JsonRewriteNode> elements = node.Elements!;
            for (int index = 0; index < elements.Count; index++)
            {
                JsonRewriteNode element = elements[index];
                path.Add(JsonPathSegment.ForIndex(element.OriginalIndex));
                JsonRewriteNode updated = WalkValue(element, op, segments, depth + 1, path, facts, node, null, out bool childChanged);
                path.RemoveAt(path.Count - 1);
                if (childChanged)
                {
                    updated.OriginalIndex = element.OriginalIndex;
                    elements[index] = updated;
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

        if (segment.Index < 0)
        {
            changed = false;
            return node;
        }

        List<JsonRewriteNode> fixedElements = node.Elements!;
        int position = FindArrayPosition(fixedElements, segment.Index);
        if (position < 0)
        {
            changed = false;
            return node;
        }

        path.Add(JsonPathSegment.ForIndex(segment.Index));
        JsonRewriteNode existing = fixedElements[position];
        JsonRewriteNode updatedElement = WalkValue(existing, op, segments, depth + 1, path, facts, node, null, out bool elementChanged);
        path.RemoveAt(path.Count - 1);
        if (elementChanged)
        {
            updatedElement.OriginalIndex = existing.OriginalIndex;
            fixedElements[position] = updatedElement;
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
                return ApplyProject(node, op.AllowedKeys!, op.When, out changed);
            case JsonRewriteOpKind.ReplaceSubtree:
                {
                    if (!JsonRewritePredicates.EvaluateReplaceWhen(op.When, facts, path.Count > 0 ? path[^1].Index : -1))
                    {
                        changed = false;
                        return node;
                    }

                    string concretePath = op.Producer == JsonSubtreeProducer.ChatLegacyFunctionMessage
                        ? JsonPath.Format(path)
                        : string.Empty;
                    JsonRewriteNode produced = JsonRewriteProducers.Produce(op.Producer, node, parent, facts, concretePath);
                    changed = !ReferenceEquals(produced, node);
                    return produced;
                }

            case JsonRewriteOpKind.RewriteString:
                {
                    if (op.When != JsonPatchPredicate.None)
                    {
                        if (!JsonRewritePredicates.IsFactsMarked(op.When))
                        {
                            throw JsonRewritePredicates.Unsupported(op.When);
                        }

                        if (facts is null || !facts.IsPathMarked(JsonPath.Format(path), op.When))
                        {
                            changed = false;
                            return node;
                        }
                    }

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
                return ApplyRemoveArrayElements(node, op, path, facts, parent, out changed);
            default:
                changed = false;
                return node;
        }
    }

    private static JsonRewriteNode ApplyProject(
        JsonRewriteNode node,
        string[] allowedKeys,
        JsonPatchPredicate when,
        out bool changed)
    {
        if (!JsonRewritePredicates.EvaluateProjectWhen(when, node))
        {
            changed = false;
            return node;
        }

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
        JsonRewriteNode? parent,
        out bool changed)
    {
        if (node.Kind != JsonRewriteNodeKind.Array)
        {
            changed = false;
            return node;
        }

        string concretePath = JsonPath.Format(path);
        // A facts-marked predicate is decided by the scan's per-index marks, so an unmarked path
        // removes nothing instead of falling through to the structural dispatch. The streaming arm
        // decides the same way in ShouldRemoveArrayElement.
        bool useFacts = JsonRewritePredicates.IsFactsMarked(op.Predicate)
            || (facts is not null && facts.HasArrayRemovalMarks(concretePath, op.Predicate));
        HashSet<string>? callIds = !useFacts && op.Predicate == JsonPatchPredicate.ResponsesUnresolvableItem
            ? JsonRewritePredicates.CollectResponsesFunctionCallIds(node.Elements!)
            : null;
        List<JsonRewriteNode> kept = [];
        bool removed = false;
        for (int index = 0; index < node.Elements!.Count; index++)
        {
            JsonRewriteNode element = node.Elements[index];
            bool remove;
            if (useFacts)
            {
                remove = JsonRewritePredicates.EvaluateFactsMarkedArrayElement(
                    facts,
                    concretePath,
                    op.Predicate,
                    element.OriginalIndex);
            }
            else if (callIds is not null)
            {
                remove = JsonRewritePredicates.IsUnresolvableResponsesItem(element, callIds);
            }
            else
            {
                remove = JsonRewritePredicates.EvaluateArrayPredicate(op.Predicate, element, path, parent);
            }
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
            List<JsonRewriteNode> elements = node.Elements!;
            for (int index = 0; index < elements.Count; index++)
            {
                JsonRewriteNode element = elements[index];
                path.Add(JsonPathSegment.ForIndex(element.OriginalIndex));
                JsonRewriteNode updated = ApplySet(element, op, segments, depth + 1, path, facts, out bool childChanged);
                path.RemoveAt(path.Count - 1);
                if (childChanged)
                {
                    updated.OriginalIndex = element.OriginalIndex;
                    elements[index] = updated;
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

        if (segment.Index < 0)
        {
            changed = false;
            return node;
        }

        List<JsonRewriteNode> fixedElements = node.Elements!;
        int position = FindArrayPosition(fixedElements, segment.Index);
        if (position < 0)
        {
            changed = false;
            return node;
        }

        path.Add(JsonPathSegment.ForIndex(segment.Index));
        JsonRewriteNode existing = fixedElements[position];
        JsonRewriteNode updatedElement = ApplySet(existing, op, segments, depth + 1, path, facts, out bool elementChanged);
        path.RemoveAt(path.Count - 1);
        if (elementChanged)
        {
            updatedElement.OriginalIndex = existing.OriginalIndex;
            fixedElements[position] = updatedElement;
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
                bool remove = JsonRewritePredicates.ShouldRemoveProperty(
                    node,
                    property,
                    op.Predicate,
                    JsonPath.Format(path),
                    facts);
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
            List<JsonRewriteNode> lastElements = node.Elements!;
            string arrayPath = JsonPath.Format(path);
            if (last.IsWildcard)
            {
                for (int index = lastElements.Count - 1; index >= 0; index--)
                {
                    if (ShouldRemoveArrayElement(lastElements[index], op.Predicate, facts, arrayPath))
                    {
                        lastElements.RemoveAt(index);
                        removed = true;
                    }
                }
            }
            else if (last.Index >= 0
                && FindArrayPosition(lastElements, last.Index) is int position and >= 0
                && ShouldRemoveArrayElement(lastElements[position], op.Predicate, facts, arrayPath))
            {
                lastElements.RemoveAt(position);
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
        List<JsonRewriteNode> elements = node.Elements!;
        if (segment.IsWildcard)
        {
            for (int index = 0; index < elements.Count; index++)
            {
                JsonRewriteNode element = elements[index];
                path.Add(JsonPathSegment.ForIndex(element.OriginalIndex));
                JsonRewriteNode updated = ApplyRemove(element, op, segments, depth + 1, path, facts, out bool childChanged);
                path.RemoveAt(path.Count - 1);
                if (childChanged)
                {
                    updated.OriginalIndex = element.OriginalIndex;
                    elements[index] = updated;
                    any = true;
                }
            }
        }
        else if (segment.Index >= 0)
        {
            int position = FindArrayPosition(elements, segment.Index);
            if (position < 0)
            {
                changed = false;
                return node;
            }

            path.Add(JsonPathSegment.ForIndex(segment.Index));
            JsonRewriteNode element = elements[position];
            JsonRewriteNode updated = ApplyRemove(element, op, segments, depth + 1, path, facts, out bool childChanged);
            path.RemoveAt(path.Count - 1);
            if (childChanged)
            {
                updated.OriginalIndex = element.OriginalIndex;
                elements[position] = updated;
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

    private static bool ShouldRemoveArrayElement(
        JsonRewriteNode element,
        JsonPatchPredicate predicate,
        RequestFacts? facts,
        string arrayPath) =>
        JsonRewritePredicates.IsFactsMarked(predicate)
            ? JsonRewritePredicates.EvaluateFactsMarkedArrayElement(facts, arrayPath, predicate, element.OriginalIndex)
            : JsonRewritePredicates.ShouldRemoveElement(element, predicate);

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
        List<JsonRewriteNode> elements = node.Elements!;
        if (segment.IsWildcard)
        {
            for (int index = 0; index < elements.Count; index++)
            {
                JsonRewriteNode element = elements[index];
                path.Add(JsonPathSegment.ForIndex(element.OriginalIndex));
                JsonRewriteNode updated = ApplyRename(element, op, segments, depth + 1, path, out bool childChanged);
                path.RemoveAt(path.Count - 1);
                if (childChanged)
                {
                    updated.OriginalIndex = element.OriginalIndex;
                    elements[index] = updated;
                    any = true;
                }
            }
        }
        else if (segment.Index >= 0)
        {
            int position = FindArrayPosition(elements, segment.Index);
            if (position < 0)
            {
                changed = false;
                return node;
            }

            path.Add(JsonPathSegment.ForIndex(segment.Index));
            JsonRewriteNode element = elements[position];
            JsonRewriteNode updated = ApplyRename(element, op, segments, depth + 1, path, out bool childChanged);
            path.RemoveAt(path.Count - 1);
            if (childChanged)
            {
                updated.OriginalIndex = element.OriginalIndex;
                elements[position] = updated;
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

    private static int FindArrayPosition(List<JsonRewriteNode> elements, int originalIndex)
    {
        for (int index = 0; index < elements.Count; index++)
        {
            if (elements[index].OriginalIndex == originalIndex)
            {
                return index;
            }
        }

        return -1;
    }
}
