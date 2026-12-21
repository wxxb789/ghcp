using System.Buffers;
using System.Text;
using System.Text.Json;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// One <see cref="Utf8JsonReader"/> pass over a Responses SSE frame's data, collecting the identity
/// and terminal facts along with superseded members at every depth. Facts point at the winning
/// values (JavaScript <c>JSON.parse</c> semantics); edits are offsets into the original data.
/// </summary>
internal static class ResponsesFrameScanner
{
    private static readonly JsonReaderOptions ReaderOptions = new()
    {
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        MaxDepth = 1024,
    };

    public static ResponsesFrameFacts Scan(ReadOnlyMemory<byte> data, out ResponsesFrameEdits deletions)
    {
        deletions = default;
        ReadOnlySpan<byte> span = data.Span;
        int offset = span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF ? 3 : 0;
        ReadOnlySpan<byte> slice = span[offset..];
        if (slice.IsEmpty)
        {
            return default;
        }

        var scan = new FrameScan(span, offset);
        try
        {
            var reader = new Utf8JsonReader(slice, ReaderOptions);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return default;
            }

            scan.ReadObject(ref reader, ObjectRole.Root);
            if (reader.Read())
            {
                return default;
            }

            deletions = scan.Deletions;
            return scan.Facts;
        }
        catch (JsonException)
        {
            return default;
        }
        catch (InvalidOperationException)
        {
            return default;
        }
        finally
        {
            scan.Dispose();
        }
    }

    private enum ObjectRole
    {
        Other,
        Root,
        Response,
        Item,
    }

    private enum Property
    {
        Other,
        Type,
        Response,
        OutputIndex,
        ItemId,
        Item,
        ResponseId,
        Status,
        Error,
        OutputItemId,
    }

    private static Property Classify(ObjectRole role, ReadOnlySpan<byte> rawName, string? decodedName) =>
        role switch
        {
            ObjectRole.Root when NameIs(rawName, decodedName, "type"u8, "type") => Property.Type,
            ObjectRole.Root when NameIs(rawName, decodedName, "response"u8, "response") => Property.Response,
            ObjectRole.Root when NameIs(rawName, decodedName, "output_index"u8, "output_index") => Property.OutputIndex,
            ObjectRole.Root when NameIs(rawName, decodedName, "item_id"u8, "item_id") => Property.ItemId,
            ObjectRole.Root when NameIs(rawName, decodedName, "item"u8, "item") => Property.Item,
            ObjectRole.Response when NameIs(rawName, decodedName, "id"u8, "id") => Property.ResponseId,
            ObjectRole.Response when NameIs(rawName, decodedName, "status"u8, "status") => Property.Status,
            ObjectRole.Response when NameIs(rawName, decodedName, "error"u8, "error") => Property.Error,
            ObjectRole.Item when NameIs(rawName, decodedName, "id"u8, "id") => Property.OutputItemId,
            _ => Property.Other,
        };

    private static bool NameIs(ReadOnlySpan<byte> rawName, string? decodedName, ReadOnlySpan<byte> utf8, string text) =>
        decodedName is null ? rawName.SequenceEqual(utf8) : decodedName == text;

    private static string? ReadString(scoped ref Utf8JsonReader reader) =>
        reader.TokenType == JsonTokenType.String ? JsonWireString.Decode(ref reader) : null;

    private static bool IsTruthy(scoped ref Utf8JsonReader reader) =>
        reader.TokenType switch
        {
            JsonTokenType.True or JsonTokenType.StartArray or JsonTokenType.StartObject => true,
            JsonTokenType.String => !reader.ValueSpan.IsEmpty,
            JsonTokenType.Number => reader.TryGetDouble(out double number) && number != 0,
            _ => false,
        };

    private ref struct FrameScan(ReadOnlySpan<byte> data, int offset)
    {
        private const int SmallObjectMemberLimit = 32;

        private readonly ReadOnlySpan<byte> _data = data;
        private readonly int _offset = offset;
        private FactsBuilder _facts = new();
        private ResponsesFrameEdits _deletions;
        private SeenMember[]? _seen;
        private int _seenCount;

        public readonly ResponsesFrameFacts Facts => _facts.ToFacts();

        public readonly ResponsesFrameEdits Deletions => _deletions;

        public void ReadObject(scoped ref Utf8JsonReader reader, ObjectRole role)
        {
            int mark = _seenCount;
            Dictionary<string, (int Start, int ValueEnd)>? wideObject = null;
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    _seenCount = mark;
                    return;
                }

                int nameStart = (int)reader.TokenStartIndex + _offset;
                int nameLength = reader.ValueSpan.Length;
                string? decodedName = reader.ValueIsEscaped ? JsonWireString.Decode(ref reader) : null;
                Property property = Classify(role, reader.ValueSpan, decodedName);
                if (!reader.Read())
                {
                    break;
                }

                ObjectRole childRole = ReadFact(ref reader, property);
                ReadValue(ref reader, childRole);
                int valueEnd = (int)reader.BytesConsumed + _offset;
                RecordMember(mark, new SeenMember(nameStart, nameLength, decodedName, valueEnd), ref wideObject);
            }

            throw new JsonException("Truncated Responses frame object.");
        }

        public readonly void Dispose()
        {
            if (_seen is not null)
            {
                ArrayPool<SeenMember>.Shared.Return(_seen, clearArray: true);
            }
        }

        private void ReadValue(scoped ref Utf8JsonReader reader, ObjectRole objectRole)
        {
            if (reader.TokenType == JsonTokenType.StartObject)
            {
                ReadObject(ref reader, objectRole);
            }
            else if (reader.TokenType == JsonTokenType.StartArray)
            {
                while (reader.Read())
                {
                    if (reader.TokenType == JsonTokenType.EndArray)
                    {
                        return;
                    }

                    ReadValue(ref reader, ObjectRole.Other);
                }

                throw new JsonException("Truncated Responses frame array.");
            }
        }

        private ObjectRole ReadFact(scoped ref Utf8JsonReader reader, Property property)
        {
            switch (property)
            {
                case Property.Type:
                    _facts.Type = ReadString(ref reader);
                    break;
                case Property.Response:
                    _facts.ResetResponse();
                    _facts.ResponseIsObject = reader.TokenType == JsonTokenType.StartObject;
                    return ObjectRole.Response;
                case Property.OutputIndex:
                    _facts.OutputIndex = reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out double index)
                        ? index
                        : null;
                    break;
                case Property.ItemId:
                    _facts.ItemId = ReadId(ref reader, out _facts.ItemIdStart, out _facts.ItemIdEnd);
                    break;
                case Property.Item:
                    _facts.ResetItem();
                    return ObjectRole.Item;
                case Property.ResponseId:
                    _facts.ResponseId = ReadId(ref reader, out _facts.ResponseIdStart, out _facts.ResponseIdEnd);
                    break;
                case Property.Status:
                    _facts.ResponseStatus = ReadString(ref reader);
                    break;
                case Property.Error:
                    _facts.ResponseErrorTruthy = IsTruthy(ref reader);
                    break;
                case Property.OutputItemId:
                    _facts.OutputItemId = ReadId(ref reader, out _facts.OutputItemIdStart, out _facts.OutputItemIdEnd);
                    break;
                default:
                    break;
            }

            return ObjectRole.Other;
        }

        private readonly string? ReadId(scoped ref Utf8JsonReader reader, out int start, out int end)
        {
            string? value = ReadString(ref reader);
            start = value is null ? -1 : (int)reader.TokenStartIndex + _offset;
            end = value is null ? -1 : (int)reader.BytesConsumed + _offset;
            return value;
        }

        private void RecordMember(int mark, SeenMember member, ref Dictionary<string, (int Start, int ValueEnd)>? wideObject)
        {
            if (wideObject is not null)
            {
                string key = DecodedName(member);
                if (wideObject.TryGetValue(key, out var previous))
                {
                    DeleteMember(previous.Start, previous.ValueEnd);
                }

                wideObject[key] = (member.Start, member.ValueEnd);
                return;
            }

            // Active objects share one scratch buffer; ordinary names compare as borrowed UTF-8.
            // Only a wide object needs a dictionary to keep lookup cost bounded.
            string? decoded = member.DecodedName;
            ReadOnlySpan<byte> raw = RawName(member);
            for (int index = mark; index < _seenCount; index++)
            {
                SeenMember previous = _seen![index];
                bool sameName = member.DecodedName is null && previous.DecodedName is null
                    ? raw.SequenceEqual(RawName(previous))
                    : string.Equals(decoded ??= Encoding.UTF8.GetString(raw), DecodedName(previous), StringComparison.Ordinal);
                if (sameName)
                {
                    DeleteMember(previous.Start, previous.ValueEnd);
                    _seen[index] = member;
                    return;
                }
            }

            if (_seenCount - mark == SmallObjectMemberLimit)
            {
                wideObject = new Dictionary<string, (int Start, int ValueEnd)>(SmallObjectMemberLimit + 1, StringComparer.Ordinal);
                for (int index = mark; index < _seenCount; index++)
                {
                    SeenMember previous = _seen![index];
                    wideObject.Add(DecodedName(previous), (previous.Start, previous.ValueEnd));
                }

                _seenCount = mark;
                wideObject.Add(decoded ?? Encoding.UTF8.GetString(raw), (member.Start, member.ValueEnd));
                return;
            }

            if (_seen is null || _seenCount == _seen.Length)
            {
                SeenMember[] larger = ArrayPool<SeenMember>.Shared.Rent(_seen is null ? SmallObjectMemberLimit : _seen.Length * 2);
                if (_seen is not null)
                {
                    _seen.AsSpan(0, _seenCount).CopyTo(larger);
                    ArrayPool<SeenMember>.Shared.Return(_seen, clearArray: true);
                }

                _seen = larger;
            }

            _seen[_seenCount++] = member;
        }

        private readonly ReadOnlySpan<byte> RawName(SeenMember member) => _data.Slice(member.Start + 1, member.NameLength);

        private readonly string DecodedName(SeenMember member) => member.DecodedName ?? Encoding.UTF8.GetString(RawName(member));

        private void DeleteMember(int start, int valueEnd)
        {
            // A subsequent member proves this value is followed by a comma. Preserve whitespace after it.
            while (_data[valueEnd] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            {
                valueEnd++;
            }

            _deletions.Add(start, valueEnd + 1, null);
        }
    }

    private readonly struct SeenMember(int start, int nameLength, string? decodedName, int valueEnd)
    {
        public int Start { get; } = start;

        public int NameLength { get; } = nameLength;

        public string? DecodedName { get; } = decodedName;

        public int ValueEnd { get; } = valueEnd;
    }

    private struct FactsBuilder
    {
        public string? Type;
        public string? ResponseId;
        public int ResponseIdStart;
        public int ResponseIdEnd;
        public bool ResponseIsObject;
        public string? ResponseStatus;
        public bool ResponseErrorTruthy;
        public double? OutputIndex;
        public string? ItemId;
        public int ItemIdStart;
        public int ItemIdEnd;
        public string? OutputItemId;
        public int OutputItemIdStart;
        public int OutputItemIdEnd;

        public FactsBuilder()
        {
            Type = null;
            ResponseId = null;
            ResponseIdStart = -1;
            ResponseIdEnd = -1;
            ResponseIsObject = false;
            ResponseStatus = null;
            ResponseErrorTruthy = false;
            OutputIndex = null;
            ItemId = null;
            ItemIdStart = -1;
            ItemIdEnd = -1;
            OutputItemId = null;
            OutputItemIdStart = -1;
            OutputItemIdEnd = -1;
        }

        public void ResetResponse()
        {
            ResponseId = null;
            ResponseIdStart = -1;
            ResponseIdEnd = -1;
            ResponseIsObject = false;
            ResponseStatus = null;
            ResponseErrorTruthy = false;
        }

        public void ResetItem()
        {
            OutputItemId = null;
            OutputItemIdStart = -1;
            OutputItemIdEnd = -1;
        }

        public readonly ResponsesFrameFacts ToFacts() =>
            new()
            {
                IsValidObject = true,
                Type = Type,
                ResponseId = ResponseId,
                ResponseIdStart = ResponseIdStart,
                ResponseIdEnd = ResponseIdEnd,
                ResponseIsObject = ResponseIsObject,
                ResponseStatus = ResponseStatus,
                ResponseErrorTruthy = ResponseErrorTruthy,
                OutputIndex = OutputIndex,
                ItemId = ItemId,
                ItemIdStart = ItemIdStart,
                ItemIdEnd = ItemIdEnd,
                OutputItemId = OutputItemId,
                OutputItemIdStart = OutputItemIdStart,
                OutputItemIdEnd = OutputItemIdEnd,
            };
    }
}
