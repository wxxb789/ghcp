using System.Buffers;
using System.Text;
using System.Text.Json;
using Ghcp.Kernel.JsJson;

namespace Ghcp.Kernel.JsonRewrite;

/// <summary>
/// One forward <see cref="Utf8JsonReader"/> driven patch pass. Containers that ops target are walked
/// with span frames; untouched values are copied verbatim. A container whose remaining ops cannot
/// change a byte inside it (proved on its own raw span, see <see cref="SubtreeCannotChange"/>) is
/// copied verbatim as well. Only ReplaceSubtree targets and array elements whose predicate must see
/// prior ops are buffered.
/// </summary>
internal sealed partial class JsonRewriteStream : IDisposable
{
    private static readonly JsonReaderOptions ReaderOptions = new()
    {
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        MaxDepth = 1024,
    };

    private static readonly byte[] EmptyObjectBytes = "{}"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> NullBytes = "null"u8.ToArray();

    private readonly ReadOnlyMemory<byte> _input;
    private readonly IReadOnlyList<JsonRewriteOp> _ops;
    private readonly RequestFacts? _facts;
    private PathEntry[] _path;
    private byte[] _objectKinds;
    private int _depth;

    public JsonRewriteStream(ReadOnlyMemory<byte> input, IReadOnlyList<JsonRewriteOp> ops, RequestFacts? facts)
    {
        _input = input;
        _ops = ops;
        _facts = facts;
        _path = ArrayPool<PathEntry>.Shared.Rent(16);
        _objectKinds = ArrayPool<byte>.Shared.Rent(16);
    }

    public void Dispose()
    {
        ArrayPool<PathEntry>.Shared.Return(_path, clearArray: false);
        ArrayPool<byte>.Shared.Return(_objectKinds, clearArray: false);
    }

    public bool Execute(JsonRewriteBuffer output, bool hadBom)
    {
        if (hadBom)
        {
            Span<byte> bom = output.GetSpan(3);
            bom[0] = 0xEF;
            bom[1] = 0xBB;
            bom[2] = 0xBF;
            output.Advance(3);
        }

        var rootProbe = new Utf8JsonReader(_input.Span, ReaderOptions);
        if (!rootProbe.Read())
        {
            throw new JsonException("invalid JSON document");
        }

        if (rootProbe.TokenType is not (JsonTokenType.StartObject or JsonTokenType.StartArray) && rootProbe.Read())
        {
            throw new JsonException("trailing data");
        }

        bool changed = false;
        using (var writer = new Utf8JsonWriter(output))
        {
            WriteValue(writer, _input, ref changed, 0, 0, _ops.Count, parentAssistantWithToolCalls: false);
            writer.Flush();
        }

        return changed;
    }

    private void WriteValue(
        Utf8JsonWriter writer,
        ReadOnlyMemory<byte> value,
        ref bool changed,
        int depth,
        int start,
        int end,
        bool parentAssistantWithToolCalls)
    {
        ReadOnlyMemory<byte> current = value;
        int position = start;
        while (position < end)
        {
            JsonTokenType kind = ReadFirstTokenKind(current.Span);
            int transform = FindNextValueTransform(kind, depth, position, end);
            if (transform < 0)
            {
                break;
            }

            if (HasRelevantOpBetween(kind, depth, position, transform))
            {
                current = Materialize(current, kind, depth, position, transform, parentAssistantWithToolCalls, ref changed);
            }

            if (TryApplyValueTransform(_ops[transform], ref current, depth, parentAssistantWithToolCalls))
            {
                changed = true;
            }

            position = transform + 1;
        }

        StreamRemaining(writer, current, ref changed, depth, position, end, parentAssistantWithToolCalls);
    }

    private ReadOnlyMemory<byte> Materialize(
        ReadOnlyMemory<byte> value,
        JsonTokenType kind,
        int depth,
        int start,
        int end,
        bool parentAssistantWithToolCalls,
        ref bool changed)
    {
        if (SubtreeCannotChange(value, kind, depth, start, end))
        {
            return value;
        }

        using var buffer = new JsonRewriteBuffer(Math.Max(64, value.Length + 32));
        bool localChanged = false;
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteValue(writer, value, ref localChanged, depth, start, end, parentAssistantWithToolCalls);
            writer.Flush();
        }

        if (!localChanged)
        {
            return value;
        }

        changed = true;
        return buffer.WrittenMemory.ToArray();
    }

    private int FindNextValueTransform(JsonTokenType kind, int depth, int start, int end)
    {
        for (int index = start; index < end; index++)
        {
            JsonRewriteOp op = _ops[index];
            if (!IsBodyOp(op) || op.Path.Segments.Length != depth || !PrefixMatches(op, depth))
            {
                continue;
            }

            switch (op.Kind)
            {
                case JsonRewriteOpKind.ReplaceSubtree when MatchesReplaceWhen(op, depth):
                case JsonRewriteOpKind.SetAtPath:
                case JsonRewriteOpKind.RewriteString:
                case JsonRewriteOpKind.ClampNumber:
                    return index;
                case JsonRewriteOpKind.ProjectObject when kind != JsonTokenType.StartObject:
                case JsonRewriteOpKind.RemoveArrayElementsWhere when kind != JsonTokenType.StartArray:
                    return index;
            }
        }

        return -1;
    }

    private bool TryApplyValueTransform(
        JsonRewriteOp op,
        ref ReadOnlyMemory<byte> current,
        int depth,
        bool parentAssistantWithToolCalls)
    {
        switch (op.Kind)
        {
            case JsonRewriteOpKind.SetAtPath:
                {
                    ReadOnlyMemory<byte> encoded = op.Value!.Encoded;
                    if (current.Span.SequenceEqual(encoded.Span))
                    {
                        return false;
                    }

                    current = encoded;
                    return true;
                }

            case JsonRewriteOpKind.ProjectObject:
                if (op.When == JsonPatchPredicate.None)
                {
                    current = EmptyObjectBytes;
                    return true;
                }

                if (op.When == JsonPatchPredicate.MessagesCacheControlExtraKeys)
                {
                    if (ReadFirstTokenKind(current.Span) == JsonTokenType.StartArray
                        && ArrayElementCount(current) > 0)
                    {
                        current = EmptyObjectBytes;
                        return true;
                    }

                    return false;
                }

                throw JsonRewritePredicates.Unsupported(op.When);

            case JsonRewriteOpKind.RewriteString:
                if (op.Transform != JsonStringTransform.SubagentMarkerStrip)
                {
                    throw new NotSupportedException($"The string transform '{op.Transform}' has no implementation.");
                }

                if (op.When != JsonPatchPredicate.None && !JsonRewritePredicates.IsFactsMarked(op.When))
                {
                    throw JsonRewritePredicates.Unsupported(op.When);
                }

                if (!MayContainSubagentMarker(current))
                {
                    return false;
                }

                if (op.When != JsonPatchPredicate.None
                    && (_facts is null || !_facts.IsPathMarked(BuildConcretePath(), op.When)))
                {
                    return false;
                }

                return TryRewriteMarkerString(current, out current);

            case JsonRewriteOpKind.ClampNumber:
                return TryClampNumber(op, current, out current);

            case JsonRewriteOpKind.ReplaceSubtree:
                return TryApplyProducer(op.Producer, ref current, depth, parentAssistantWithToolCalls);

            default:
                return false;
        }
    }

    private static bool TryRewriteMarkerString(ReadOnlyMemory<byte> current, out ReadOnlyMemory<byte> replacement)
    {
        replacement = current;
        if (!MayContainSubagentMarker(current))
        {
            return false;
        }

        ReadOnlySpan<byte> span = current.Span;
        var reader = new Utf8JsonReader(span, ReaderOptions);
        if (!reader.Read() || reader.TokenType != JsonTokenType.String)
        {
            return false;
        }

        string text = JsonWireString.Decode(ref reader);
        string stripped = SubagentMarkerText.Strip(text, out _);
        if (string.Equals(stripped, text, StringComparison.Ordinal))
        {
            return false;
        }

        replacement = JsonWireString.Encode(stripped);
        return true;
    }

    private static bool MayContainSubagentMarker(ReadOnlyMemory<byte> current)
        => MayContainMarker(current.Span);

    private static bool TryClampNumber(
        JsonRewriteOp op,
        ReadOnlyMemory<byte> current,
        out ReadOnlyMemory<byte> replacement)
    {
        replacement = current;
        var reader = new Utf8JsonReader(current.Span, ReaderOptions);
        if (!reader.Read() || reader.TokenType != JsonTokenType.Number || !reader.TryGetDouble(out double value))
        {
            return false;
        }

        double clamped = value;
        if (op.Minimum is { } minimum && clamped < minimum)
        {
            clamped = minimum;
        }

        if (op.Maximum is { } maximum && clamped > maximum)
        {
            clamped = maximum;
        }

        if (clamped == value)
        {
            return false;
        }

        string text = JsNumberText.Format(clamped);
        replacement = Encoding.UTF8.GetBytes(text);
        return true;
    }

    private bool TryApplyProducer(
        JsonSubtreeProducer producer,
        ref ReadOnlyMemory<byte> current,
        int depth,
        bool parentAssistantWithToolCalls)
    {
        JsonTokenType kind = ReadFirstTokenKind(current.Span);
        switch (producer)
        {
            case JsonSubtreeProducer.ChatMessageContentNormalize:
                if (kind == JsonTokenType.String)
                {
                    if (parentAssistantWithToolCalls && IsEmptyJsonString(current.Span))
                    {
                        current = NullBytes;
                        return true;
                    }

                    return false;
                }

                if (kind != JsonTokenType.StartArray)
                {
                    return false;
                }

                break;
            case JsonSubtreeProducer.ChatStopToArray when kind != JsonTokenType.String:
            case JsonSubtreeProducer.ChatToolNormalize when kind != JsonTokenType.StartObject:
            case JsonSubtreeProducer.ChatToolChoiceNormalize when kind is not (JsonTokenType.String or JsonTokenType.StartObject):
            case JsonSubtreeProducer.ChatLegacyFunctionsToTools when kind != JsonTokenType.StartArray:
            case JsonSubtreeProducer.ChatLegacyFunctionCallToToolChoice when kind is not (JsonTokenType.String or JsonTokenType.StartObject):
            case JsonSubtreeProducer.ChatLegacyFunctionMessage when kind != JsonTokenType.StartObject:
                return false;
        }

        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(current, rejectDuplicateKeys: false);
        if (!parsed.Success)
        {
            return false;
        }

        JsonRewriteNode node = parsed.Root!;
        string concretePath = producer == JsonSubtreeProducer.ChatLegacyFunctionMessage
            ? BuildConcretePath()
            : string.Empty;
        bool parentIsToolResultBlock = depth > 0 && _objectKinds[depth - 1] != 0;
        JsonRewriteNode produced = JsonRewriteProducers.Produce(
            producer,
            node,
            parentAssistantWithToolCalls,
            _facts,
            concretePath,
            parentIsToolResultBlock);
        if (ReferenceEquals(produced, node))
        {
            return false;
        }

        current = JsonRewriteSerializer.Serialize(produced);
        return true;
    }

    private static bool IsEmptyJsonString(ReadOnlySpan<byte> span)
    {
        int start = 0;
        int end = span.Length;
        while (start < end && IsWhitespace(span[start]))
        {
            start++;
        }

        while (end > start && IsWhitespace(span[end - 1]))
        {
            end--;
        }

        return end - start == 2 && span[start] == (byte)'"' && span[start + 1] == (byte)'"';
    }

    private static bool IsWhitespace(byte value) =>
        value is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    private void StreamRemaining(
        Utf8JsonWriter writer,
        ReadOnlyMemory<byte> value,
        ref bool changed,
        int depth,
        int start,
        int end,
        bool parentAssistantWithToolCalls)
    {
        JsonTokenType kind = ReadFirstTokenKind(value.Span);
        if (!AnyBodyOpApplies(kind, depth, start, end))
        {
            WriteRawValue(writer, value, depth, kind);
            return;
        }

        if (SubtreeCannotChange(value, kind, depth, start, end))
        {
            WriteRawValue(writer, value, depth, kind);
            return;
        }

        switch (kind)
        {
            case JsonTokenType.StartObject:
                WriteObjectFrame(writer, value, ref changed, depth, start, end, parentAssistantWithToolCalls);
                return;
            case JsonTokenType.StartArray:
                WriteArrayFrame(writer, value, ref changed, depth, start, end, parentAssistantWithToolCalls);
                return;
            default:
                writer.WriteRawValue(value.Span, skipInputValidation: true);
                return;
        }
    }

    private static void WriteRawValue(Utf8JsonWriter writer, ReadOnlyMemory<byte> value, int depth, JsonTokenType kind)
    {
        if (depth == 0 && kind is JsonTokenType.StartObject or JsonTokenType.StartArray)
        {
            ValidateRootTrailing(value.Span);
        }

        writer.WriteRawValue(value.Span, skipInputValidation: true);
    }

    private static void ValidateRootTrailing(ReadOnlySpan<byte> span)
    {
        var reader = new Utf8JsonReader(span, ReaderOptions);
        if (!reader.Read())
        {
            throw new JsonException("invalid JSON document");
        }

        reader.Skip();
        if (reader.Read())
        {
            throw new JsonException("trailing data");
        }
    }

    private bool AnyBodyOpApplies(JsonTokenType kind, int depth, int start, int end)
    {
        bool container = kind is JsonTokenType.StartObject or JsonTokenType.StartArray;
        for (int index = start; index < end; index++)
        {
            JsonRewriteOp op = _ops[index];
            if (!IsBodyOp(op))
            {
                continue;
            }

            int length = op.Path.Segments.Length;
            if (length < depth)
            {
                continue;
            }

            if (length == depth)
            {
                if (PrefixMatches(op, depth)
                    && (op.Kind != JsonRewriteOpKind.ReplaceSubtree || MatchesReplaceWhen(op, depth)))
                {
                    return true;
                }

                continue;
            }

            if (container && PrefixMatches(op, depth))
            {
                return true;
            }
        }

        return false;
    }

    private bool HasRelevantOpBetween(JsonTokenType kind, int depth, int start, int end)
    {
        if (start >= end)
        {
            return false;
        }

        return AnyBodyOpApplies(kind, depth, start, end);
    }

    private static bool IsBodyOp(JsonRewriteOp op) =>
        op.Kind is not (JsonRewriteOpKind.HeaderSet or JsonRewriteOpKind.HeaderRemove);

    private bool MatchesReplaceWhen(JsonRewriteOp op, int depth) =>
        JsonRewritePredicates.EvaluateReplaceWhen(
            op.When,
            _facts,
            depth > 0 && _path[depth - 1].IsArray ? _path[depth - 1].Index : -1);

    private static JsonTokenType ReadFirstTokenKind(ReadOnlySpan<byte> span)
    {
        var reader = new Utf8JsonReader(span, ReaderOptions);
        if (!reader.Read())
        {
            throw new JsonException("invalid JSON value");
        }

        return reader.TokenType;
    }

    private bool PrefixMatches(JsonRewriteOp op, int depth)
    {
        JsonPathSegment[] segments = op.Path.Segments;
        for (int index = 0; index < depth; index++)
        {
            JsonPathSegment segment = segments[index];
            PathEntry entry = _path[index];
            if (segment.IsArray)
            {
                if (!entry.IsArray || (!segment.IsWildcard && segment.Index != entry.Index))
                {
                    return false;
                }

                continue;
            }

            if (entry.IsArray || !PathEntryNameEquals(entry, segment.Property!))
            {
                return false;
            }
        }

        return true;
    }

    private static bool PathEntryNameEquals(PathEntry entry, string expected)
    {
        if (entry.Name is not null)
        {
            return string.Equals(entry.Name, expected, StringComparison.Ordinal);
        }

        return RawPropertyTokenEquals(entry.RawName, expected);
    }

    private static bool RawPropertyTokenEquals(ReadOnlyMemory<byte> rawMemory, string expected)
    {
        ReadOnlySpan<byte> raw = rawMemory.Span;
        bool escaped = raw.IndexOf((byte)'\\') >= 0;
        if (!escaped)
        {
            if (raw.Length != expected.Length + 2 || raw[0] != (byte)'"' || raw[^1] != (byte)'"')
            {
                return false;
            }

            for (int index = 0; index < expected.Length; index++)
            {
                char character = expected[index];
                if (character > 0x7F || raw[index + 1] != (byte)character)
                {
                    return false;
                }
            }

            return true;
        }

        return string.Equals(DecodeRawPropertyToken(rawMemory), expected, StringComparison.Ordinal);
    }

    private static string DecodeRawPropertyToken(ReadOnlyMemory<byte> rawMemory)
    {
        var reader = new Utf8JsonReader(rawMemory.Span, ReaderOptions);
        if (!reader.Read())
        {
            throw new JsonException("invalid property name token");
        }

        return JsonWireString.Decode(ref reader);
    }

    private string BuildConcretePath()
    {
        var builder = new StringBuilder();
        for (int index = 0; index < _depth; index++)
        {
            PathEntry entry = _path[index];
            if (entry.IsArray)
            {
                builder.Append('[').Append(entry.Index).Append(']');
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append('.');
            }

            builder.Append(entry.Name ?? DecodeRawPropertyToken(entry.RawName));
        }

        return builder.ToString();
    }

    private void EnsurePathCapacity()
    {
        if (_depth < _path.Length && _depth < _objectKinds.Length)
        {
            return;
        }

        int size = Math.Max(Math.Max(_path.Length, _objectKinds.Length) * 2, _depth + 1);
        PathEntry[] larger = ArrayPool<PathEntry>.Shared.Rent(size);
        _path.AsSpan(0, _depth).CopyTo(larger);
        ArrayPool<PathEntry>.Shared.Return(_path, clearArray: false);
        _path = larger;
        byte[] largerKinds = ArrayPool<byte>.Shared.Rent(size);
        _objectKinds.AsSpan(0, _objectKinds.Length).CopyTo(largerKinds);
        ArrayPool<byte>.Shared.Return(_objectKinds, clearArray: false);
        _objectKinds = largerKinds;
    }

    private void PushProperty(ReadOnlyMemory<byte> rawName, string? name)
    {
        EnsurePathCapacity();
        _path[_depth++] = new PathEntry
        {
            IsArray = false,
            RawName = rawName,
            Name = name,
        };
    }

    private void PushIndex(int index)
    {
        EnsurePathCapacity();
        _path[_depth++] = new PathEntry
        {
            IsArray = true,
            Index = index,
        };
    }

    private void Pop() => _depth--;

    private struct PathEntry
    {
        public bool IsArray;
        public int Index;
        public ReadOnlyMemory<byte> RawName;
        public string? Name;
    }
}
