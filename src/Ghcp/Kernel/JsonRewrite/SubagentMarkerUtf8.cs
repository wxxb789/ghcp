using System.Buffers;
using System.Text;
using System.Text.Json;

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

    /// <summary>The surviving text is <c>text[..beforeLength]</c> and <c>text[afterStart..]</c>.</summary>
    public static bool TryLocateRemoval(ReadOnlyMemory<byte> text, out int beforeLength, out int afterStart)
    {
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
        if (end < 0 || !IsJsonObject(text[jsonStart..end]))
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

    private static bool IsJsonObject(ReadOnlyMemory<byte> json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object;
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
