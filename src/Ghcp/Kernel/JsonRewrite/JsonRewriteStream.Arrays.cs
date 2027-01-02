using System.Buffers;
using System.Text.Json;

namespace Ghcp.Kernel.JsonRewrite;

internal sealed partial class JsonRewriteStream
{
    private void WriteArrayFrame(
        Utf8JsonWriter writer,
        ReadOnlyMemory<byte> value,
        ref bool changed,
        int depth,
        int start,
        int end,
        bool parentAssistantWithToolCalls)
    {
        _ = parentAssistantWithToolCalls;
        EnsurePathCapacity();
        _objectKinds[depth] = 0;
        ArrayEntry[] entries = ArrayPool<ArrayEntry>.Shared.Rent(16);
        int count = 0;
        try
        {
            CollectArrayEntries(value, ref entries, ref count, start, depth);
            ArrayTarget target = ArrayTarget.Other;
            if (depth > 0 && !_path[depth - 1].IsArray)
            {
                if (PathEntryNameEquals(_path[depth - 1], "messages"))
                {
                    target = ArrayTarget.Messages;
                }
                else if (PathEntryNameEquals(_path[depth - 1], "content") && IsInsideInputPath(depth))
                {
                    target = ArrayTarget.ResponsesMessageContent;
                }
                else if (PathEntryNameEquals(_path[depth - 1], "content"))
                {
                    target = ArrayTarget.Content;
                }
                else if (PathEntryNameEquals(_path[depth - 1], "system"))
                {
                    target = ArrayTarget.System;
                }
                else if (depth == 1 && PathEntryNameEquals(_path[depth - 1], "input"))
                {
                    target = ArrayTarget.ResponsesInput;
                }
            }

            ApplyArrayStructuralOps(entries, ref count, depth, start, end, target, ref changed);

            writer.WriteStartArray();
            for (int index = 0; index < count; index++)
            {
                ArrayEntry entry = entries[index];
                PushIndex(entry.OriginalIndex);
                WriteValue(writer, entry.Value, ref changed, depth + 1, entry.StartOp, end, parentAssistantWithToolCalls: false);
                Pop();
            }

            writer.WriteEndArray();
        }
        finally
        {
            ArrayPool<ArrayEntry>.Shared.Return(entries, clearArray: false);
        }
    }

    private static void CollectArrayEntries(
        ReadOnlyMemory<byte> value,
        ref ArrayEntry[] entries,
        ref int count,
        int start,
        int depth)
    {
        int capacity = entries.Length;
        var reader = new Utf8JsonReader(value.Span, ReaderOptions);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
        {
            throw new JsonException("invalid array");
        }

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray)
            {
                break;
            }

            JsonTokenType valueKind = reader.TokenType;
            int valueStart = (int)reader.TokenStartIndex;
            if (valueKind is JsonTokenType.StartObject or JsonTokenType.StartArray)
            {
                reader.Skip();
            }

            int valueEnd = (int)reader.BytesConsumed;
            if (count == capacity)
            {
                ArrayEntry[] larger = ArrayPool<ArrayEntry>.Shared.Rent(capacity * 2);
                entries.AsSpan(0, count).CopyTo(larger);
                ArrayPool<ArrayEntry>.Shared.Return(entries, clearArray: false);
                entries = larger;
                capacity = larger.Length;
            }

            int originalIndex = count;
            entries[count++] = new ArrayEntry
            {
                Value = value.Slice(valueStart, valueEnd - valueStart),
                Kind = valueKind,
                StartOp = start,
                OriginalIndex = originalIndex,
            };
        }

        if (depth == 0 && reader.Read())
        {
            throw new JsonException("trailing data");
        }
    }

    private bool IsInsideInputPath(int depth)
    {
        return depth == 3
            && !_path[0].IsArray
            && PathEntryNameEquals(_path[0], "input")
            && _path[1].IsArray
            && !_path[2].IsArray
            && PathEntryNameEquals(_path[2], "content");
    }

    private void ApplyArrayStructuralOps(
        ArrayEntry[] entries,
        ref int count,
        int depth,
        int start,
        int end,
        ArrayTarget target,
        ref bool changed)
    {
        for (int index = start; index < end; index++)
        {
            JsonRewriteOp op = _ops[index];
            if (!IsBodyOp(op))
            {
                continue;
            }

            int length = op.Path.Segments.Length;
            if (length < depth || !PrefixMatches(op, depth))
            {
                continue;
            }

            if (length == depth)
            {
                if (op.Kind == JsonRewriteOpKind.RemoveArrayElementsWhere)
                {
                    ApplyRemoveArrayElements(entries, ref count, depth, target, op.Predicate, index, ref changed);
                }

                continue;
            }

            if (length != depth + 1)
            {
                continue;
            }

            JsonPathSegment last = op.Path.Segments[depth];
            if (!last.IsArray)
            {
                continue;
            }

            switch (op.Kind)
            {
                case JsonRewriteOpKind.RemoveAtPath:
                    ApplyRemoveArrayElementsByPath(entries, ref count, depth, target, last, op.Predicate, index, ref changed);
                    break;
                case JsonRewriteOpKind.SetAtPath:
                    ApplySetArrayElement(entries, count, last, op.Value!.Encoded, depth, index, ref changed);
                    break;
            }
        }
    }

    private void ApplyRemoveArrayElements(
        ArrayEntry[] entries,
        ref int count,
        int depth,
        ArrayTarget target,
        JsonPatchPredicate predicate,
        int opIndex,
        ref bool changed)
    {
        if (_facts is not null && _facts.RemovesNothing(predicate))
        {
            return;
        }

        bool anyMarks = _facts is not null && _facts.HasAnyArrayRemovalMarks;
        string path = anyMarks ? BuildConcretePath() : PredicatePath(predicate);
        bool useFacts = anyMarks && _facts!.HasArrayRemovalMarks(path, predicate);

        int write = 0;
        HashSet<string>? callIds = !useFacts && predicate == JsonPatchPredicate.ResponsesUnresolvableItem
            ? CollectResponsesCallIds(entries, count)
            : null;
        for (int read = 0; read < count; read++)
        {
            ArrayEntry entry = entries[read];
            bool remove;
            if (useFacts)
            {
                remove = _facts!.IsArrayElementRemoved(path, predicate, entry.OriginalIndex);
            }
            else
            {
                PushIndex(entry.OriginalIndex);
                try
                {
                    remove = ShouldRemoveArrayElement(
                        entry,
                        path,
                        depth + 1,
                        target,
                        predicate,
                        opIndex,
                        ref changed,
                        callIds);
                }
                finally
                {
                    Pop();
                }
            }

            if (remove)
            {
                changed = true;
                continue;
            }

            if (write != read)
            {
                entries[write] = entries[read];
            }

            write++;
        }

        if (write != count)
        {
            count = write;
        }
    }

    // Only a facts-marked predicate reads the concrete path; building it for the others is wasted.
    private string PredicatePath(JsonPatchPredicate predicate) =>
        JsonRewritePredicates.IsFactsMarked(predicate) ? BuildConcretePath() : string.Empty;

    private void ApplyRemoveArrayElementsByPath(
        ArrayEntry[] entries,
        ref int count,
        int depth,
        ArrayTarget target,
        JsonPathSegment segment,
        JsonPatchPredicate predicate,
        int opIndex,
        ref bool changed)
    {
        string arrayPath = PredicatePath(predicate);
        int write = 0;
        for (int read = 0; read < count; read++)
        {
            ArrayEntry entry = entries[read];
            bool selected = segment.IsWildcard || segment.Index == entry.OriginalIndex;
            bool remove = false;
            if (selected)
            {
                PushIndex(entry.OriginalIndex);
                try
                {
                    remove = ShouldRemoveArrayElement(entry, arrayPath, depth + 1, target, predicate, opIndex, ref changed);
                }
                finally
                {
                    Pop();
                }
            }

            if (remove)
            {
                changed = true;
                continue;
            }

            if (write != read)
            {
                entries[write] = entries[read];
            }

            write++;
        }

        count = write;
    }

    private void ApplySetArrayElement(
        ArrayEntry[] entries,
        int count,
        JsonPathSegment segment,
        ReadOnlyMemory<byte> encoded,
        int depth,
        int opIndex,
        ref bool changed)
    {
        for (int index = 0; index < count; index++)
        {
            ArrayEntry entry = entries[index];
            if (!segment.IsWildcard && segment.Index != entry.OriginalIndex)
            {
                continue;
            }

            bool earlierRelevant = entry.StartOp < opIndex && HasArrayElementRelevantOp(entry, depth, opIndex);
            if (!earlierRelevant && entry.Value.Span.SequenceEqual(encoded.Span))
            {
                continue;
            }

            entries[index].Value = encoded;
            entries[index].Kind = ReadFirstTokenKind(encoded.Span);
            entries[index].StartOp = opIndex + 1;
            changed = true;
        }
    }

    private bool HasArrayElementRelevantOp(ArrayEntry entry, int depth, int opIndex)
    {
        PushIndex(entry.OriginalIndex);
        try
        {
            return HasRelevantOpBetween(entry.Kind, depth + 1, entry.StartOp, opIndex);
        }
        finally
        {
            Pop();
        }
    }

    /// <summary>
    /// True when an op in <c>[entry.StartOp, opIndex)</c> reaching this element can write one of the
    /// tokens <see cref="ElementMayBeRemoved"/> scans for.
    /// </summary>
    private bool EarlierOpMayIntroducePredicateToken(
        ArrayEntry entry,
        int elementDepth,
        JsonPatchPredicate predicate,
        int opIndex)
    {
        if (entry.StartOp >= opIndex)
        {
            return false;
        }

        for (int index = entry.StartOp; index < opIndex; index++)
        {
            JsonRewriteOp op = _ops[index];
            if (!IsBodyOp(op))
            {
                continue;
            }

            int length = op.Path.Segments.Length;
            if (length < elementDepth || !PrefixMatches(op, elementDepth))
            {
                continue;
            }

            switch (op.Kind)
            {
                case JsonRewriteOpKind.SetAtPath:
                    // The written value is known, so it only introduces a token when its own bytes can
                    // contain one; a set writes a whole value, so no token can straddle into it.
                    if (ElementMayBeRemoved(predicate, op.Value!.Encoded))
                    {
                        return true;
                    }

                    continue;
                case JsonRewriteOpKind.ReplaceSubtree:
                    // A producer's output is only known at run time.
                    return true;
                case JsonRewriteOpKind.RemoveArrayElementsWhere:
                    // A nested removal can empty an array inside the element, but only where the
                    // element's own token already decides the match: the placeholder filter needs a
                    // written `type` value, and a marker-emptied removal only removes elements that
                    // already carry the marker or an emptiness token inside this one.
                    if (predicate == JsonPatchPredicate.MessagesPlaceholderThinking
                        || op.Predicate == predicate)
                    {
                        continue;
                    }

                    return true;
                case JsonRewriteOpKind.RewriteString when op.Transform != JsonStringTransform.SubagentMarkerStrip
                    || (op.When != JsonPatchPredicate.None && !JsonRewritePredicates.IsFactsMarked(op.When)):
                case JsonRewriteOpKind.ProjectObject when op.When is not (JsonPatchPredicate.None or JsonPatchPredicate.MessagesCacheControlExtraKeys):
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Answers the predicate on the element with <c>[entry.StartOp, opIndex)</c> applied. The applied
    /// bytes are written into a pooled buffer and copied out only when the element is going to be
    /// removed, because a surviving element is emitted again by the array frame: the walk needs those
    /// bytes only to decide.
    /// </summary>
    private bool ElementMayBeRemovedAfterEarlierOps(
        ArrayEntry entry,
        int elementDepth,
        JsonPatchPredicate predicate,
        int opIndex,
        out ReadOnlyMemory<byte> current,
        ref bool changed)
    {
        current = entry.Value;
        if (SubtreeCannotChange(entry.Value, entry.Kind, elementDepth, entry.StartOp, opIndex))
        {
            return ElementMayBeRemoved(predicate, entry.Value.Span);
        }

        using var buffer = new JsonRewriteBuffer(Math.Max(64, entry.Value.Length + 32));
        bool localChanged = false;
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteValue(
                writer,
                entry.Value,
                ref localChanged,
                elementDepth,
                entry.StartOp,
                opIndex,
                parentAssistantWithToolCalls: false);
            writer.Flush();
        }

        if (!localChanged)
        {
            return ElementMayBeRemoved(predicate, entry.Value.Span);
        }

        if (!ElementMayBeRemoved(predicate, buffer.WrittenMemory.Span))
        {
            return false;
        }

        changed = true;
        current = buffer.WrittenMemory.ToArray();
        return true;
    }

    private bool ShouldRemoveArrayElement(
        ArrayEntry entry,
        string arrayPath,
        int elementDepth,
        ArrayTarget target,
        JsonPatchPredicate predicate,
        int opIndex,
        ref bool changed,
        HashSet<string>? callIds = null)
    {
        // The raw bytes are only the predicate's input when no earlier op can introduce the token it
        // looks for: a set, a replace or a nested array removal can write an empty string, null, an
        // empty array, a marker or a type value, so element bytes without the token prove nothing
        // until those ops are applied. The removal families that only delete or rewrite what they
        // name keep the raw proof.
        bool tokenMayArrive = EarlierOpMayIntroducePredicateToken(entry, elementDepth, predicate, opIndex);
        if (!tokenMayArrive && !ElementMayBeRemoved(predicate, entry.Value.Span))
        {
            return false;
        }

        ReadOnlyMemory<byte> current = entry.Value;
        if (HasRelevantOpBetween(entry.Kind, elementDepth, entry.StartOp, opIndex))
        {
            if (!ElementMayBeRemovedAfterEarlierOps(
                    entry,
                    elementDepth,
                    predicate,
                    opIndex,
                    out current,
                    ref changed))
            {
                return false;
            }
        }

        if (predicate == JsonPatchPredicate.SubagentMarkerEmptied
            && TryFastMarkerEmptied(target, current, out bool definitive))
        {
            return definitive;
        }

        return predicate switch
        {
            JsonPatchPredicate.None => true,
            JsonPatchPredicate.Null => ReadFirstTokenKind(current.Span) == JsonTokenType.Null,
            JsonPatchPredicate.Falsy => IsJsFalsyRaw(current),
            JsonPatchPredicate.ChatDeltaRoleDropped => IsNullOrFalsyStringOrDeveloperRaw(current),
            JsonPatchPredicate.SubagentMarkerEmptied => EvaluateMarkerEmptiedDom(target, current),
            JsonPatchPredicate.ResponsesUnresolvableItem => EvaluateResponsesUnresolvableItem(current, callIds!),
            JsonPatchPredicate.MessagesPlaceholderThinking => EvaluatePlaceholderThinking(current),
            _ when JsonRewritePredicates.IsFactsMarked(predicate) =>
                JsonRewritePredicates.EvaluateFactsMarkedArrayElement(_facts, arrayPath, predicate, entry.OriginalIndex),
            _ => throw JsonRewritePredicates.Unsupported(predicate),
        };
    }

    private static bool TryFastMarkerEmptied(ArrayTarget target, ReadOnlyMemory<byte> value, out bool result)
    {
        result = false;
        if (target == ArrayTarget.Messages)
        {
            var reader = new Utf8JsonReader(value.Span, ReaderOptions);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return false;
            }

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                bool isContent = reader.ValueTextEquals("content"u8);
                if (!reader.Read())
                {
                    return false;
                }

                if (isContent)
                {
                    if (reader.TokenType != JsonTokenType.String)
                    {
                        return false;
                    }

                    ReadOnlySpan<byte> raw = reader.ValueSpan;
                    if (!raw.IsEmpty && !JsonStringProbe.MayContainMarker(raw))
                    {
                        result = false;
                        return true;
                    }

                    return false;
                }

                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                {
                    reader.Skip();
                }
            }

            return false;
        }

        if (target is ArrayTarget.Content or ArrayTarget.System)
        {
            var reader = new Utf8JsonReader(value.Span, ReaderOptions);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return false;
            }

            bool typeText = false;
            bool typeKnown = false;
            bool textPlainNonEmpty = false;
            bool textSeen = false;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                bool isType = reader.ValueTextEquals("type"u8);
                bool isText = reader.ValueTextEquals("text"u8);
                if (!reader.Read())
                {
                    return false;
                }

                if (isType)
                {
                    typeKnown = reader.TokenType == JsonTokenType.String;
                    typeText = typeKnown && reader.ValueTextEquals("text"u8);
                    if (!typeKnown)
                    {
                        return false;
                    }
                }
                else if (isText)
                {
                    textSeen = true;
                    if (reader.TokenType == JsonTokenType.String)
                    {
                        ReadOnlySpan<byte> raw = reader.ValueSpan;
                        textPlainNonEmpty = !raw.IsEmpty && !JsonStringProbe.MayContainMarker(raw);
                        if (!textPlainNonEmpty)
                        {
                            return false;
                        }
                    }
                    else
                    {
                        return false;
                    }
                }

                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                {
                    reader.Skip();
                }
            }

            if (typeKnown && !typeText)
            {
                result = false;
                return true;
            }

            if (typeText && textSeen && textPlainNonEmpty)
            {
                result = false;
                return true;
            }

            return false;
        }

        return false;
    }

    private static bool EvaluateMarkerEmptiedDom(ArrayTarget target, ReadOnlyMemory<byte> value)
    {
        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(value, rejectDuplicateKeys: false);
        if (!parsed.Success)
        {
            return false;
        }

        return target switch
        {
            ArrayTarget.Messages => JsonRewritePredicates.IsMarkerEmptiedMessage(parsed.Root!),
            ArrayTarget.Content or ArrayTarget.System => JsonRewritePredicates.IsEmptyTextPart(parsed.Root!),
            ArrayTarget.ResponsesInput => JsonRewritePredicates.IsResponsesMarkerEmptiedItem(parsed.Root!),
            ArrayTarget.ResponsesMessageContent => JsonRewritePredicates.IsEmptyResponsesTextPart(parsed.Root!),
            _ => false,
        };
    }

    private static HashSet<string> CollectResponsesCallIds(ArrayEntry[] entries, int count)
    {
        var items = new List<JsonRewriteNode>(count);
        for (int index = 0; index < count; index++)
        {
            JsonRewriteParseResult parsed = JsonRewriteParser.Parse(entries[index].Value, rejectDuplicateKeys: false);
            if (parsed.Success)
            {
                items.Add(parsed.Root!);
            }
        }

        return JsonRewritePredicates.CollectResponsesFunctionCallIds(items);
    }

    private static bool EvaluateResponsesUnresolvableItem(
        ReadOnlyMemory<byte> value,
        HashSet<string> callIds)
    {
        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(value, rejectDuplicateKeys: false);
        return parsed.Success && JsonRewritePredicates.IsUnresolvableResponsesItem(parsed.Root!, callIds);
    }

    private static bool EvaluatePlaceholderThinkingDom(ReadOnlyMemory<byte> value)
    {
        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(value, rejectDuplicateKeys: false);
        return parsed.Success && JsonRewriteMessagesPredicates.IsPlaceholderThinking(parsed.Root!);
    }

    private static bool IsJsFalsyRaw(ReadOnlyMemory<byte> value)
    {
        var reader = new Utf8JsonReader(value.Span, ReaderOptions);
        if (!reader.Read())
        {
            return false;
        }

        return reader.TokenType switch
        {
            JsonTokenType.Null or JsonTokenType.False => true,
            JsonTokenType.Number => reader.TryGetDouble(out double number) && number == 0,
            JsonTokenType.String => reader.ValueSpan.IsEmpty,
            _ => false,
        };
    }

    private static bool IsNullOrFalsyStringOrDeveloperRaw(ReadOnlyMemory<byte> value)
    {
        var reader = new Utf8JsonReader(value.Span, ReaderOptions);
        if (!reader.Read())
        {
            return false;
        }

        return reader.TokenType switch
        {
            JsonTokenType.Null or JsonTokenType.False => true,
            JsonTokenType.Number => reader.TryGetDouble(out double number) && number == 0,
            JsonTokenType.String => reader.ValueSpan.IsEmpty || reader.ValueTextEquals("developer"u8),
            _ => false,
        };
    }

    private static bool IsEmptyArray(ReadOnlyMemory<byte> value)
    {
        var reader = new Utf8JsonReader(value.Span, ReaderOptions);
        return reader.Read()
            && reader.TokenType == JsonTokenType.StartArray
            && reader.Read()
            && reader.TokenType == JsonTokenType.EndArray;
    }

    private static bool StringTokenEquals(ReadOnlyMemory<byte> value, ReadOnlySpan<byte> expected)
    {
        var reader = new Utf8JsonReader(value.Span, ReaderOptions);
        return reader.Read() && reader.TokenType == JsonTokenType.String && reader.ValueTextEquals(expected);
    }

    private static int ArrayElementCount(ReadOnlyMemory<byte> value)
    {
        var reader = new Utf8JsonReader(value.Span, ReaderOptions);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray)
        {
            return 0;
        }

        int count = 0;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray)
            {
                return count;
            }

            count++;
            if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
            {
                reader.Skip();
            }
        }

        return count;
    }
}
