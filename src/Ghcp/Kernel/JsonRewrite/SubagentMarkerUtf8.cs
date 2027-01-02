using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;

namespace Ghcp.Kernel.JsonRewrite;

/// <summary>
/// <see cref="SubagentMarkerText.Strip"/> over decoded UTF-8, for the request rewrite: the same marker,
/// reminder and JavaScript-whitespace rules without a UTF-16 string on the way. Text holding a lone
/// surrogate has no UTF-8 form and stays on the UTF-16 path.
/// </summary>
internal static class SubagentMarkerUtf8
{
    private static ReadOnlySpan<byte> ReminderOpen => "<system-reminder>"u8;

    private static ReadOnlySpan<byte> ReminderClose => "</system-reminder>"u8;

    /// <summary>
    /// What stripping the marker does to a quoted string token, without materializing its text. False
    /// for text that has no UTF-8 form (a lone surrogate): the caller takes the UTF-16 path.
    /// </summary>
    public static bool TryInspect(
        ReadOnlySpan<byte> token,
        out bool changed,
        out bool emptied,
        out SubagentMarkerPayload? marker)
    {
        changed = false;
        emptied = false;
        marker = null;
        var reader = new Utf8JsonReader(token);
        if (!reader.Read() || reader.TokenType != JsonTokenType.String || !Utf8.IsValid(reader.ValueSpan))
        {
            return false;
        }

        // Unescaping never grows a JSON string.
        byte[] text = ArrayPool<byte>.Shared.Rent(reader.ValueSpan.Length);
        try
        {
            int length;
            try
            {
                length = reader.CopyString(text);
            }
            catch (InvalidOperationException) when (reader.ValueIsEscaped)
            {
                return false;
            }

            changed = TryLocateRemoval(
                text.AsMemory(0, length), readPayload: true, out int beforeLength, out int afterStart, out marker);
            emptied = changed ? beforeLength == 0 && afterStart == length : length == 0;
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(text, clearArray: false);
        }
    }

    /// <summary>The surviving text is <c>text[..beforeLength]</c> and <c>text[afterStart..]</c>.</summary>
    public static bool TryLocateRemoval(ReadOnlyMemory<byte> text, out int beforeLength, out int afterStart) =>
        TryLocateRemoval(text, readPayload: false, out beforeLength, out afterStart, out _);

    private static bool TryLocateRemoval(
        ReadOnlyMemory<byte> text,
        bool readPayload,
        out int beforeLength,
        out int afterStart,
        out SubagentMarkerPayload? marker)
    {
        marker = null;
        beforeLength = 0;
        afterStart = 0;
        ReadOnlySpan<byte> span = text.Span;
        int start = span.IndexOf(SubagentMarkerText.PrefixUtf8);
        if (start < 0)
        {
            return false;
        }

        int afterPrefix = start + SubagentMarkerText.PrefixUtf8.Length;
        int jsonStart = span[afterPrefix..].IndexOf((byte)'{');
        if (jsonStart < 0)
        {
            return false;
        }

        jsonStart += afterPrefix;
        int end = FindJsonObjectEnd(span, jsonStart);
        if (end < 0 || !TryReadObject(text[jsonStart..end], readPayload, out marker))
        {
            return false;
        }

        int removalStart = start;
        int removalEnd = end;
        int reminderStart = start > 0 ? span[..(start + 1)].LastIndexOf(ReminderOpen) : -1;
        int reminderEnd = span[end..].IndexOf(ReminderClose);
        if (reminderStart >= 0 && reminderEnd >= 0)
        {
            removalStart = reminderStart;
            removalEnd = end + reminderEnd + ReminderClose.Length;
        }

        beforeLength = removalStart;
        while (beforeLength > 0
            && Rune.DecodeLastFromUtf8(span[..beforeLength], out Rune last, out int lastLength) == OperationStatus.Done
            && IsJsWhitespace(last))
        {
            beforeLength -= lastLength;
        }

        afterStart = removalEnd;
        while (afterStart < span.Length
            && Rune.DecodeFromUtf8(span[afterStart..], out Rune first, out int firstLength) == OperationStatus.Done
            && IsJsWhitespace(first))
        {
            afterStart += firstLength;
        }

        return true;
    }

    private static bool IsJsWhitespace(Rune rune) => rune.IsBmp && SubagentMarkerText.IsJsWhitespace((char)rune.Value);

    private static bool TryReadObject(ReadOnlyMemory<byte> json, bool readPayload, out SubagentMarkerPayload? marker)
    {
        marker = null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            marker = readPayload ? SubagentMarkerPayload.FromObject(document.RootElement) : null;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static int FindJsonObjectEnd(ReadOnlySpan<byte> text, int start)
    {
        int depth = 0;
        bool inString = false;
        bool escaped = false;

        for (int index = start; index < text.Length; index++)
        {
            byte value = text[index];
            if (escaped)
            {
                escaped = false;
                continue;
            }

            if (value == '\\')
            {
                escaped = true;
                continue;
            }

            if (value == '"')
            {
                inString = !inString;
                continue;
            }

            if (inString)
            {
                continue;
            }

            if (value == '{')
            {
                depth++;
                continue;
            }

            if (value == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return index + 1;
                }
            }
        }

        return -1;
    }
}
