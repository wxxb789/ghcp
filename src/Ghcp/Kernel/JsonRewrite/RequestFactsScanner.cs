using System.Buffers;
using System.Text.Json;
using System.Text.Unicode;

namespace Ghcp.Kernel.JsonRewrite;

/// <summary>
/// One read-only <see cref="Utf8JsonReader"/> pass over a contiguous request buffer. The session owns
/// UTF-8/BOM preparation, JSON syntax framing and duplicate-key detection; protocol scanners drive the
/// reader to collect only the small facts validation and patching need.
/// </summary>
public ref struct RequestFactsScanner
{
    private const int MaximumDepth = 1024;
    private const int InitialSeenCapacity = 64;
    private static readonly JsonReaderOptions Options = new()
    {
        CommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        MaxDepth = MaximumDepth,
    };

    private ReadOnlyMemory<byte> _slice;
    private SeenName[]? _seen;
    private int _seenCount;

    public ReadOnlyMemory<byte> Slice => _slice;

    public bool HadBom { get; private set; }

    public bool Prepare(ReadOnlyMemory<byte> body, out JsonRewriteParseFailure failure)
    {
        ReadOnlySpan<byte> span = body.Span;
        bool hadBom = span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF;
        ReadOnlyMemory<byte> slice = hadBom ? body[3..] : body;
        if (!Utf8.IsValid(slice.Span))
        {
            failure = JsonRewriteParseFailure.InvalidUtf8;
            return false;
        }

        if (slice.IsEmpty)
        {
            failure = JsonRewriteParseFailure.Malformed;
            return false;
        }

        _slice = slice;
        HadBom = hadBom;
        failure = JsonRewriteParseFailure.None;
        return true;
    }

    public Utf8JsonReader CreateReader() => new(_slice.Span, Options);

    public int Mark() => _seenCount;

    public void Restore(int mark) => _seenCount = mark;

    /// <summary>Records the current property-name token and rejects a decoded duplicate in the object.</summary>
    public void ClaimPropertyName(int mark, ref Utf8JsonReader reader)
    {
        int start = (int)reader.TokenStartIndex;
        int length = reader.ValueSpan.Length + 2;
        ReadOnlySpan<byte> raw = _slice.Span.Slice(start, length);
        bool escaped = raw.IndexOf((byte)'\\') >= 0;
        string? decoded = null;

        for (int index = mark; index < _seenCount; index++)
        {
            SeenName previous = _seen![index];
            if (!escaped && !previous.Escaped)
            {
                if (raw.SequenceEqual(_slice.Span.Slice(previous.Start, previous.Length)))
                {
                    throw new DuplicateNameException();
                }

                continue;
            }

            decoded ??= DecodeToken(start, length);
            string previousText = previous.Decoded ?? DecodeToken(previous.Start, previous.Length);
            if (string.Equals(decoded, previousText, StringComparison.Ordinal))
            {
                throw new DuplicateNameException();
            }
        }

        EnsureSeenCapacity(_seenCount + 1);
        _seen![_seenCount++] = new SeenName(start, length, escaped, decoded);
    }

    /// <summary>Traverses an arbitrary value, checking duplicates in every nested object.</summary>
    public void SkipValue(ref Utf8JsonReader reader)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.StartObject:
                {
                    int mark = Mark();
                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.EndObject)
                        {
                            Restore(mark);
                            return;
                        }

                        if (reader.TokenType != JsonTokenType.PropertyName)
                        {
                            throw new JsonException("expected property name");
                        }

                        ClaimPropertyName(mark, ref reader);
                        if (!reader.Read())
                        {
                            throw new JsonException("truncated object");
                        }

                        SkipValue(ref reader);
                    }

                    throw new JsonException("truncated object");
                }

            case JsonTokenType.StartArray:
                {
                    while (reader.Read())
                    {
                        if (reader.TokenType == JsonTokenType.EndArray)
                        {
                            return;
                        }

                        SkipValue(ref reader);
                    }

                    throw new JsonException("truncated array");
                }

            default:
                return;
        }
    }

    public bool Finish(ref Utf8JsonReader reader, out JsonRewriteParseFailure failure)
    {
        try
        {
            if (reader.Read())
            {
                failure = JsonRewriteParseFailure.Malformed;
                return false;
            }
        }
        catch (JsonException)
        {
            failure = JsonRewriteParseFailure.Malformed;
            return false;
        }

        failure = JsonRewriteParseFailure.None;
        return true;
    }

    public void Dispose()
    {
        if (_seen is not null)
        {
            ArrayPool<SeenName>.Shared.Return(_seen, clearArray: false);
            _seen = null;
        }
    }

    private void EnsureSeenCapacity(int required)
    {
        if (_seen is not null && _seen.Length >= required)
        {
            return;
        }

        int capacity = _seen is null ? InitialSeenCapacity : _seen.Length * 2;
        while (capacity < required)
        {
            capacity *= 2;
        }

        SeenName[] larger = ArrayPool<SeenName>.Shared.Rent(capacity);
        if (_seen is not null)
        {
            _seen.AsSpan(0, _seenCount).CopyTo(larger);
            ArrayPool<SeenName>.Shared.Return(_seen, clearArray: false);
        }

        _seen = larger;
    }

    private string DecodeToken(int start, int length)
    {
        ReadOnlySpan<byte> token = _slice.Span.Slice(start, length);
        var reader = new Utf8JsonReader(token);
        if (!reader.Read() || reader.TokenType is not (JsonTokenType.String or JsonTokenType.PropertyName))
        {
            throw new JsonException("invalid property name token");
        }

        return JsonWireString.Decode(ref reader);
    }

    private readonly struct SeenName
    {
        public SeenName(int start, int length, bool escaped, string? decoded)
        {
            Start = start;
            Length = length;
            Escaped = escaped;
            Decoded = decoded;
        }

        public int Start { get; }

        public int Length { get; }

        public bool Escaped { get; }

        public string? Decoded { get; }
    }

    public sealed class DuplicateNameException : Exception
    {
    }
}
