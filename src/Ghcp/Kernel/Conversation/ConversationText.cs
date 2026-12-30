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
    /// The borrowed token's content bytes when the token is an escape-free valid UTF-8 string, i.e.
    /// when those bytes are exactly the ECMAScript-escaped form of the decoded text: a raw JSON
    /// string token cannot carry a quote, a backslash or a control character, and every escape and
    /// every unpaired surrogate would have produced the backslash. Callers can therefore re-emit a
    /// long value without transcoding it to UTF-16 and escaping it back.
    /// </summary>
    public bool TryGetRawContent(out ReadOnlySpan<byte> content)
    {
        ReadOnlySpan<byte> bytes = _token.Span;
        if (bytes.Length < 2 || bytes[0] != (byte)'"' || bytes[^1] != (byte)'"')
        {
            content = default;
            return false;
        }

        ReadOnlySpan<byte> inner = bytes[1..^1];
        if (inner.IndexOf((byte)'\\') >= 0 || !Utf8.IsValid(inner))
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
        ReadOnlySpan<byte> bytes = _token.Span;
        if (bytes.IsEmpty)
        {
            JsJsonWriter.WriteString(writer, _owned ?? string.Empty);
        }
        else if (!bytes[1..^1].Contains((byte)'\\') && Utf8.IsValid(bytes))
        {
            writer.WriteRawValue(bytes, skipInputValidation: true);
        }
        else
        {
            JsJsonWriter.WriteString(writer, DecodeToken(bytes));
        }
    }

    private static string DecodeToken(ReadOnlySpan<byte> bytes)
    {
        var reader = new Utf8JsonReader(bytes);
        reader.Read();
        return JsJsonString.Decode(ref reader);
    }
}
