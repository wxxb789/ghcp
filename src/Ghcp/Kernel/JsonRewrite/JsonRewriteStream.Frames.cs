using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Ghcp.Kernel.JsonRewrite;

internal sealed partial class JsonRewriteStream
{
    private enum ArrayTarget
    {
        Other,
        Messages,
        Content,
        System,
        ResponsesInput,
        ResponsesMessageContent,
    }

    private struct ObjectEntry
    {
        public ReadOnlyMemory<byte> RawName;
        public string? Name;
        public string? DecodedName;
        public bool RawNameFallback;
        public ReadOnlyMemory<byte> Value;
        public JsonTokenType Kind;
        public int StartOp;
    }

    private struct ArrayEntry
    {
        public ReadOnlyMemory<byte> Value;
        public JsonTokenType Kind;
        public int StartOp;
        public int OriginalIndex;
    }

    private void WriteObjectFrame(
        Utf8JsonWriter writer,
        ReadOnlyMemory<byte> value,
        ref bool changed,
        int depth,
        int start,
        int end,
        bool parentAssistantWithToolCalls)
    {
        EnsurePathCapacity();
        ObjectEntry[] entries = ArrayPool<ObjectEntry>.Shared.Rent(16);
        int count = 0;
        try
        {
            CollectObjectEntries(value, ref entries, ref count, start, depth);
            byte objectKind = 0;
            for (int index = 0; index < count; index++)
            {
                ObjectEntry candidate = entries[index];
                if (EntryNameEquals(candidate, "type")
                    && (StringTokenEquals(candidate.Value, "tool_result"u8)
                        || StringTokenEquals(candidate.Value, "mcp_tool_result"u8)))
                {
                    objectKind = 1;
                    break;
                }
            }

            _objectKinds[depth] = objectKind;
            ApplyObjectStructuralOps(ref entries, ref count, depth, start, end, ref changed);

            bool roleAssistant = false;
            bool toolCallsNonEmpty = false;
            for (int index = 0; index < count; index++)
            {
                ObjectEntry entry = entries[index];
                if (!roleAssistant && EntryNameEquals(entry, "role") && StringTokenEquals(entry.Value, "assistant"u8))
                {
                    roleAssistant = true;
                }
                else if (EntryNameEquals(entry, "tool_calls") && entry.Kind == JsonTokenType.StartArray && ArrayElementCount(entry.Value) > 0)
                {
                    toolCallsNonEmpty = true;
                }
            }

            bool childParent = roleAssistant && toolCallsNonEmpty;
            bool rawNames = false;
            for (int index = 0; index < count; index++)
            {
                if (entries[index].RawNameFallback)
                {
                    rawNames = true;
                    break;
                }
            }

            if (rawNames)
            {
                WriteObjectWithRawNames(writer, entries, count, ref changed, depth, end, childParent);
                return;
            }

            writer.WriteStartObject();
            for (int index = 0; index < count; index++)
            {
                ObjectEntry entry = entries[index];
                WritePropertyName(writer, entry);
                PushProperty(entry.RawName, entry.Name ?? entry.DecodedName);
                WriteValue(writer, entry.Value, ref changed, depth + 1, entry.StartOp, end, childParent);
                Pop();
            }

            writer.WriteEndObject();
        }
        finally
        {
            ArrayPool<ObjectEntry>.Shared.Return(entries, clearArray: false);
        }
    }

    private static void CollectObjectEntries(
        ReadOnlyMemory<byte> value,
        ref ObjectEntry[] entries,
        ref int count,
        int start,
        int depth)
    {
        int capacity = entries.Length;
        var reader = new Utf8JsonReader(value.Span, ReaderOptions);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("invalid object");
        }

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                break;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                throw new JsonException("expected property name");
            }

            int nameStart = (int)reader.TokenStartIndex;
            int nameEnd = nameStart + reader.ValueSpan.Length + 2;
            if (!reader.Read())
            {
                throw new JsonException("truncated object");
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
                ObjectEntry[] larger = ArrayPool<ObjectEntry>.Shared.Rent(capacity * 2);
                entries.AsSpan(0, count).CopyTo(larger);
                ArrayPool<ObjectEntry>.Shared.Return(entries, clearArray: false);
                entries = larger;
                capacity = larger.Length;
            }

            ReadOnlyMemory<byte> rawName = value.Slice(nameStart, nameEnd - nameStart);
            var entry = new ObjectEntry
            {
                RawName = rawName,
                Value = value.Slice(valueStart, valueEnd - valueStart),
                Kind = valueKind,
                StartOp = start,
            };
            if (rawName.Span.IndexOf((byte)'\\') >= 0)
            {
                string decoded = DecodeRawPropertyToken(rawName);
                entry.DecodedName = decoded;
                entry.RawNameFallback = JsonWireString.FindUnpairedSurrogate(decoded) >= 0;
            }

            entries[count++] = entry;
        }

        if (depth == 0 && reader.Read())
        {
            throw new JsonException("trailing data");
        }
    }

    private void ApplyObjectStructuralOps(
        ref ObjectEntry[] entries,
        ref int count,
        int depth,
        int start,
        int end,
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
                if (op.Kind == JsonRewriteOpKind.ProjectObject)
                {
                    if (ShouldProjectObject(entries, count, op.When))
                    {
                        ApplyProjectObject(entries, ref count, op.AllowedKeys!, ref changed);
                    }
                }

                continue;
            }

            if (length == depth + 1)
            {
                JsonPathSegment last = op.Path.Segments[depth];
                if (last.IsArray)
                {
                    continue;
                }

                switch (op.Kind)
                {
                    case JsonRewriteOpKind.RemoveAtPath:
                        ApplyRemoveObjectProperty(entries, ref count, last.Property!, op.Predicate, depth, index, ref changed);
                        break;
                    case JsonRewriteOpKind.RenameKey:
                        ApplyRenameObjectProperty(entries, ref count, last.Property!, op.NewName!, index, ref changed);
                        break;
                    case JsonRewriteOpKind.SetAtPath:
                        ApplySetObjectProperty(ref entries, ref count, last.Property!, op.Value!.Encoded, depth, index, ref changed);
                        break;
                }

                continue;
            }

            if (op.Kind == JsonRewriteOpKind.SetAtPath && AllPropertySegments(op.Path.Segments, depth))
            {
                string nextProperty = op.Path.Segments[depth].Property!;
                if (FindEntry(entries, count, nextProperty) < 0)
                {
                    byte[] chain = BuildSetChain(op.Path.Segments, depth + 1, op.Value!.Encoded);
                    EnsureObjectCapacity(ref entries, count);
                    entries[count++] = new ObjectEntry
                    {
                        Name = nextProperty,
                        Value = chain,
                        Kind = JsonTokenType.StartObject,
                        StartOp = index + 1,
                    };
                    changed = true;
                }
            }
        }
    }

    private static void ApplyProjectObject(
        ObjectEntry[] entries,
        ref int count,
        string[] allowedKeys,
        ref bool changed)
    {
        int write = 0;
        bool removed = false;
        for (int read = 0; read < count; read++)
        {
            bool allowed = false;
            foreach (string key in allowedKeys)
            {
                if (EntryNameEquals(entries[read], key))
                {
                    allowed = true;
                    break;
                }
            }

            if (!allowed)
            {
                removed = true;
                continue;
            }

            if (write != read)
            {
                entries[write] = entries[read];
            }

            write++;
        }

        if (removed)
        {
            count = write;
            changed = true;
        }
    }

    private static bool ShouldProjectObject(ObjectEntry[] entries, int count, JsonPatchPredicate when)
    {
        switch (when)
        {
            case JsonPatchPredicate.None:
                return true;
            case JsonPatchPredicate.MessagesCacheControlExtraKeys:
                for (int index = 0; index < count; index++)
                {
                    if (!EntryNameEquals(entries[index], "type"))
                    {
                        return true;
                    }
                }

                return false;
            default:
                throw JsonRewritePredicates.Unsupported(when);
        }
    }

    private void ApplyRemoveObjectProperty(
        ObjectEntry[] entries,
        ref int count,
        string propertyName,
        JsonPatchPredicate predicate,
        int depth,
        int opIndex,
        ref bool changed)
    {
        int found = FindEntry(entries, count, propertyName);
        if (found < 0)
        {
            return;
        }

        if (!ShouldRemoveObjectEntry(entries, count, found, predicate, depth, opIndex, ref changed))
        {
            return;
        }

        RemoveEntryAt(entries, ref count, found);
        changed = true;
    }

    private bool ShouldRemoveObjectEntry(
        ObjectEntry[] entries,
        int count,
        int index,
        JsonPatchPredicate predicate,
        int depth,
        int opIndex,
        ref bool changed)
    {
        ObjectEntry entry = entries[index];
        switch (predicate)
        {
            case JsonPatchPredicate.None:
                return true;
            case JsonPatchPredicate.Null:
                return entry.Kind == JsonTokenType.Null;
            case JsonPatchPredicate.CurrentSpellingPresent:
                {
                    string? propertyName = CurrentEntryName(entry);
                    if (string.Equals(propertyName, "output_format", StringComparison.Ordinal))
                    {
                        int currentIndex = FindEntry(entries, count, "output_config");
                        if (currentIndex < 0)
                        {
                            return false;
                        }

                        ReadOnlyMemory<byte> outputConfig = CurrentEntryValue(
                            entries[currentIndex],
                            depth + 1,
                            opIndex,
                            ref changed);
                        return HasNestedOutputConfigFormat(outputConfig);
                    }

                    string? current = CurrentSpellingFor(propertyName);
                    if (current is null)
                    {
                        return false;
                    }

                    int sibling = FindEntry(entries, count, current);
                    return sibling >= 0 && entries[sibling].Kind != JsonTokenType.Null;
                }
            case JsonPatchPredicate.SubagentMarkerEmptied:
                {
                    ReadOnlyMemory<byte> current = CurrentEntryValue(entry, depth + 1, opIndex, ref changed);
                    return IsMarkerEmptiedSystemRaw(current);
                }
            case JsonPatchPredicate.ChatEmptyToolCalls:
                {
                    ReadOnlyMemory<byte> current = CurrentEntryValue(entry, depth + 1, opIndex, ref changed);
                    return IsEmptyArray(current);
                }
            case JsonPatchPredicate.Falsy:
                {
                    ReadOnlyMemory<byte> current = CurrentEntryValue(entry, depth + 1, opIndex, ref changed);
                    return IsJsFalsyRaw(current);
                }
            case JsonPatchPredicate.ChatDeltaRoleDropped:
                {
                    ReadOnlyMemory<byte> current = CurrentEntryValue(entry, depth + 1, opIndex, ref changed);
                    return IsNullOrFalsyStringOrDeveloperRaw(current);
                }
            case JsonPatchPredicate.ResponsesMessagePhase:
                {
                    int typeIndex = FindEntry(entries, count, "type");
                    if (typeIndex < 0)
                    {
                        return true;
                    }

                    ReadOnlyMemory<byte> typeValue = CurrentEntryValue(
                        entries[typeIndex],
                        depth + 1,
                        opIndex,
                        ref changed);
                    return StringTokenEquals(typeValue, "message"u8);
                }
            default:
                {
                    if (!JsonRewritePredicates.IsFactsMarked(predicate))
                    {
                        throw JsonRewritePredicates.Unsupported(predicate);
                    }

                    string path = BuildConcretePathForProperty(entry);
                    return _facts is not null && _facts.IsPathMarked(path, predicate);
                }
        }
    }

    private static bool HasNestedOutputConfigFormat(ReadOnlyMemory<byte> value)
    {
        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(value, rejectDuplicateKeys: false);
        if (!parsed.Success)
        {
            return false;
        }

        JsonRewriteNode root = parsed.Root!;
        if (root.Kind != JsonRewriteNodeKind.ObjectValue)
        {
            return false;
        }

        return root.FindProperty("format") is { Kind: not JsonRewriteNodeKind.Null };
    }

    private static bool IsMarkerEmptiedSystemRaw(ReadOnlyMemory<byte> value)
    {
        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(value, rejectDuplicateKeys: false);
        return parsed.Success && JsonRewritePredicates.IsMarkerEmptiedSystemProperty(parsed.Root!);
    }

    private ReadOnlyMemory<byte> CurrentEntryValue(
        ObjectEntry entry,
        int childDepth,
        int opIndex,
        ref bool changed)
    {
        if (entry.StartOp >= opIndex)
        {
            return entry.Value;
        }

        PushProperty(entry.RawName, entry.Name ?? entry.DecodedName);
        try
        {
            if (!HasRelevantOpBetween(entry.Kind, childDepth, entry.StartOp, opIndex))
            {
                return entry.Value;
            }

            return Materialize(entry.Value, entry.Kind, childDepth, entry.StartOp, opIndex, parentAssistantWithToolCalls: false, ref changed);
        }
        finally
        {
            Pop();
        }
    }

    private static void ApplyRenameObjectProperty(
        ObjectEntry[] entries,
        ref int count,
        string sourceName,
        string newName,
        int opIndex,
        ref bool changed)
    {
        int source = FindEntry(entries, count, sourceName);
        if (source < 0)
        {
            return;
        }

        if (string.Equals(CurrentEntryName(entries[source]), newName, StringComparison.Ordinal))
        {
            return;
        }

        int target = FindEntry(entries, count, newName);
        if (target >= 0 && target != source)
        {
            entries[target].Value = entries[source].Value;
            entries[target].Kind = entries[source].Kind;
            entries[target].StartOp = opIndex;
            RemoveEntryAt(entries, ref count, source);
        }
        else
        {
            entries[source].Name = newName;
            entries[source].RawName = default;
            entries[source].DecodedName = null;
            entries[source].RawNameFallback = false;
            entries[source].StartOp = opIndex;
        }

        changed = true;
    }

    private void ApplySetObjectProperty(
        ref ObjectEntry[] entries,
        ref int count,
        string propertyName,
        ReadOnlyMemory<byte> encoded,
        int depth,
        int opIndex,
        ref bool changed)
    {
        int existing = FindEntry(entries, count, propertyName);
        if (existing < 0)
        {
            EnsureObjectCapacity(ref entries, count);
            entries[count++] = new ObjectEntry
            {
                Name = propertyName,
                Value = encoded,
                Kind = ReadFirstTokenKind(encoded.Span),
                StartOp = opIndex + 1,
            };
            changed = true;
            return;
        }

        ObjectEntry entry = entries[existing];
        bool earlierRelevant = entry.StartOp < opIndex
            && HasChildRelevantOp(entry, depth, entry.StartOp, opIndex);
        if (!earlierRelevant && entry.Value.Span.SequenceEqual(encoded.Span))
        {
            return;
        }

        entries[existing].Value = encoded;
        entries[existing].Kind = ReadFirstTokenKind(encoded.Span);
        entries[existing].StartOp = opIndex + 1;
        changed = true;
    }

    private bool HasChildRelevantOp(ObjectEntry entry, int depth, int start, int end)
    {
        PushProperty(entry.RawName, entry.Name ?? entry.DecodedName);
        try
        {
            return HasRelevantOpBetween(entry.Kind, depth + 1, start, end);
        }
        finally
        {
            Pop();
        }
    }

    private static byte[] BuildSetChain(JsonPathSegment[] segments, int startDepth, ReadOnlyMemory<byte> value)
    {
        byte[] current = value.ToArray();
        for (int index = segments.Length - 1; index >= startDepth; index--)
        {
            byte[] name = JsonWireString.Encode(segments[index].Property!);
            var buffer = new ArrayBufferWriter<byte>(name.Length + current.Length + 4);
            buffer.Write("{"u8);
            buffer.Write(name);
            buffer.Write(":"u8);
            buffer.Write(current);
            buffer.Write("}"u8);
            current = buffer.WrittenSpan.ToArray();
        }

        return current;
    }

    private static bool AllPropertySegments(JsonPathSegment[] segments, int startDepth)
    {
        for (int index = startDepth; index < segments.Length; index++)
        {
            if (segments[index].IsArray)
            {
                return false;
            }
        }

        return true;
    }

    private static void RemoveEntryAt(ObjectEntry[] entries, ref int count, int index)
    {
        for (int move = index; move < count - 1; move++)
        {
            entries[move] = entries[move + 1];
        }

        count--;
    }

    private static int FindEntry(ObjectEntry[] entries, int count, string name)
    {
        for (int index = 0; index < count; index++)
        {
            if (EntryNameEquals(entries[index], name))
            {
                return index;
            }
        }

        return -1;
    }

    private static void EnsureObjectCapacity(ref ObjectEntry[] entries, int count)
    {
        if (count < entries.Length)
        {
            return;
        }

        ObjectEntry[] larger = ArrayPool<ObjectEntry>.Shared.Rent(entries.Length * 2);
        entries.AsSpan(0, count).CopyTo(larger);
        ArrayPool<ObjectEntry>.Shared.Return(entries, clearArray: false);
        entries = larger;
    }

    private static bool EntryNameEquals(in ObjectEntry entry, string expected)
    {
        if (entry.Name is not null)
        {
            return string.Equals(entry.Name, expected, StringComparison.Ordinal);
        }

        if (entry.DecodedName is not null)
        {
            return string.Equals(entry.DecodedName, expected, StringComparison.Ordinal);
        }

        return RawPropertyTokenEquals(entry.RawName, expected);
    }

    private static string CurrentEntryName(in ObjectEntry entry) =>
        entry.Name ?? entry.DecodedName ?? DecodeRawPropertyToken(entry.RawName);

    private static string? CurrentSpellingFor(string? propertyName) =>
        propertyName switch
        {
            "max_tokens" => "max_completion_tokens",
            "functions" => "tools",
            "function_call" => "tool_choice",
            "generate_summary" => "summary",
            _ => null,
        };

    private string BuildConcretePathForProperty(in ObjectEntry entry)
    {
        string prefix = BuildConcretePath();
        string name = CurrentEntryName(entry);
        return prefix.Length == 0 ? name : prefix + "." + name;
    }

    private static void WritePropertyName(Utf8JsonWriter writer, in ObjectEntry entry)
    {
        if (entry.Name is not null)
        {
            writer.WritePropertyName(entry.Name);
            return;
        }

        if (entry.DecodedName is not null)
        {
            writer.WritePropertyName(entry.DecodedName);
            return;
        }

        ReadOnlySpan<byte> raw = entry.RawName.Span;
        writer.WritePropertyName(raw[1..^1]);
    }

    private void WriteObjectWithRawNames(
        Utf8JsonWriter writer,
        ObjectEntry[] entries,
        int count,
        ref bool changed,
        int depth,
        int end,
        bool childParent)
    {
        var builder = new ArrayBufferWriter<byte>(256);
        builder.Write("{"u8);
        for (int index = 0; index < count; index++)
        {
            ObjectEntry entry = entries[index];
            if (index > 0)
            {
                builder.Write(","u8);
            }

            if (entry.RawNameFallback)
            {
                builder.Write(entry.RawName.Span);
            }
            else
            {
                string name = entry.Name ?? entry.DecodedName ?? DecodeRawPropertyToken(entry.RawName);
                builder.Write(JsonWireString.Encode(name));
            }

            builder.Write(":"u8);
            using var temporary = new JsonRewriteBuffer(Math.Max(64, entry.Value.Length + 16));
            bool childChanged = false;
            using (var childWriter = new Utf8JsonWriter(temporary))
            {
                PushProperty(entry.RawName, entry.Name ?? entry.DecodedName);
                WriteValue(childWriter, entry.Value, ref childChanged, depth + 1, entry.StartOp, end, childParent);
                Pop();
                childWriter.Flush();
            }

            if (childChanged)
            {
                changed = true;
            }

            builder.Write(temporary.WrittenMemory.Span);
        }

        builder.Write("}"u8);
        writer.WriteRawValue(builder.WrittenSpan, skipInputValidation: true);
    }
}
