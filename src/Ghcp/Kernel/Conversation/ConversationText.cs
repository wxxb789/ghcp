using System.Diagnostics;
using System.Text.Json;
using System.Text.Unicode;
using Ghcp.Kernel.JsJson;

namespace Ghcp.Kernel.Conversation;

/// <summary>A complete quoted JSON string token borrowed from its source, or synthesized text.</summary>
public readonly struct ConversationText
{
    private readonly ConversationJson _token;
    private readonly string? _owned;

    private ConversationText(ConversationJson token, string? owned)
    {
        _token = token;
        _owned = owned;
    }

    public static ConversationText FromOwned(string text) => new(default, text);

    /// <summary>Borrow the current string token from the source of the supplied contiguous reader.</summary>
    public static ConversationText FromToken(ConversationJson source, ref Utf8JsonReader reader)
    {
        Debug.Assert(reader.TokenType == JsonTokenType.String && !reader.HasValueSequence);
        int start = checked((int)reader.TokenStartIndex);
        int end = checked((int)reader.BytesConsumed);
        Debug.Assert(end - start == reader.ValueSpan.Length + 2);
        return new ConversationText(source.Slice(start, end - start), null);
    }

    public bool IsEmpty => _owned is { } owned ? owned.Length == 0 : _token.Span.Length <= 2;

    /// <summary>
    /// The borrowed token's byte length in its source, including both quotes; 0 for synthesized text.
    /// A caller sizing a buffer for <see cref="TryGetJsEscapedContent"/> needs it without decoding.
    /// </summary>
    public int TokenLength => _token.Span.Length;

    /// <summary>
    /// The borrowed token's content bytes when they are already exactly the ECMAScript-escaped form
    /// of the decoded text, i.e. equal to what <see cref="JsJsonWriter.WriteString"/> would write:
    /// raw bytes for every character that needs no escape, and the escapes
    /// <see cref="JsJsonString.WriteQuoted"/> spells. A raw JSON string token cannot carry a quote, a
    /// backslash, a control character or an encoded surrogate, so only the escape spellings and lone
    /// surrogates need checking; any other spelling (<c>\/</c>, <c>\u0061</c>, an escaped surrogate
    /// pair) is rejected and the caller transcodes instead. Callers can therefore re-emit a long value
    /// without transcoding it to UTF-16 and escaping it back.
    /// </summary>
    public bool TryGetJsEscapedContent(out ReadOnlySpan<byte> content)
    {
        ReadOnlySpan<byte> bytes = _token.Span;
        if (bytes.Length < 2 || bytes[0] != (byte)'"' || bytes[^1] != (byte)'"')
        {
            content = default;
            return false;
        }

        ReadOnlySpan<byte> inner = bytes[1..^1];
        if (!IsJsSpelling(inner))
        {
            content = default;
            return false;
        }

        content = inner;
        return true;
    }

    public string Decode()
    {
        if (_owned is not null)
        {
            return _owned;
        }

        ReadOnlySpan<byte> bytes = _token.Span;
        if (bytes.IsEmpty)
        {
            return string.Empty;
        }

        return DecodeToken(bytes);
    }

    public void WriteTo(Utf8JsonWriter writer)
    {
        ReadOnlySpan<byte> bytes = _token.Span;
        if (!bytes.IsEmpty)
        {
            writer.WriteRawValue(bytes, skipInputValidation: true);
        }
        else if (_owned is { } owned && JsJsonString.FindUnpairedSurrogate(owned) >= 0)
        {
            JsJsonWriter.WriteString(writer, owned);
        }
        else
        {
            writer.WriteStringValue(_owned ?? string.Empty);
        }
    }

    /// <summary>Write the logical value with ECMAScript escaping rather than keeping the token spelling.</summary>
    public void WriteJsTo(Utf8JsonWriter writer)
    {
        if (TryGetJsEscapedContent(out _))
        {
            writer.WriteRawValue(_token.Span, skipInputValidation: true);
        }
        else
        {
            JsJsonWriter.WriteString(writer, _owned ?? string.Empty);
        }
    }

    private static bool IsJsSpelling(ReadOnlySpan<byte> inner)
    {
        int position = 0;
        int highSurrogateEnd = -1;
        while (true)
        {
            int offset = inner[position..].IndexOf((byte)'\\');
            if (offset < 0)
            {
                // A raw byte can be neither a quote, a backslash nor a control character inside a JSON
                // string token, and a valid UTF-8 sequence cannot denote a surrogate: nothing else
                // needs escaping.
                return Utf8.IsValid(inner);
            }

            int start = position + offset;
            int end = start + 2;
            if (end > inner.Length)
            {
                return false;
            }

            byte escape = inner[start + 1];
            if (escape is (byte)'"' or (byte)'\\' or (byte)'b' or (byte)'t' or (byte)'n' or (byte)'f' or (byte)'r')
            {
                highSurrogateEnd = -1;
            }
            else if (escape == (byte)'u')
            {
                end = start + 6;
                if (end > inner.Length
                    || !TryParseLowerHex(inner.Slice(start + 2, 4), out int code)
                    || !IsCanonicalUnicodeEscape(code))
                {
                    return false;
                }

                // A lone high surrogate is escaped; a low surrogate right after it would form a pair,
                // which the JS escaper writes as the raw four-byte sequence instead.
                if (code is >= 0xD800 and <= 0xDBFF)
                {
                    highSurrogateEnd = end;
                    position = end;
                    continue;
                }

                if (code is >= 0xDC00 and <= 0xDFFF && highSurrogateEnd == start)
                {
                    return false;
                }

                highSurrogateEnd = -1;
            }
            else
            {
                return false;
            }

            position = end;
        }
    }

    private static bool IsCanonicalUnicodeEscape(int code) => code switch
    {
        >= 0xD800 and <= 0xDBFF => true,
        >= 0xDC00 and <= 0xDFFF => true,
        // Only the C0 controls without a named escape are written as \uXXXX.
        < 0x20 and not (0x08 or 0x09 or 0x0A or 0x0C or 0x0D) => true,
        _ => false,
    };

    private static bool TryParseLowerHex(ReadOnlySpan<byte> digits, out int value)
    {
        value = 0;
        foreach (byte digit in digits)
        {
            int nibble = digit switch
            {
                >= (byte)'0' and <= (byte)'9' => digit - '0',
                >= (byte)'a' and <= (byte)'f' => digit - ('a' - 10),
                _ => -1,
            };
            if (nibble < 0)
            {
                value = 0;
                return false;
            }

            value = (value << 4) | nibble;
        }

        return true;
    }

    private static string DecodeToken(ReadOnlySpan<byte> bytes)
    {
        var reader = new Utf8JsonReader(bytes);
        reader.Read();
        return JsJsonString.Decode(ref reader);
    }
}
