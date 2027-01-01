using System.Text.Json;

namespace Ghcp.Kernel.JsonRewrite;

/// <summary>
/// Subagent-marker detection and stripping matching ghc-proxy `src/core/capi/subagent-marker.ts:345-459`,
/// including JavaScript's whitespace set for trimEnd/trimStart.
/// </summary>
public static class SubagentMarkerText
{
    public const string Prefix = "__SUBAGENT_MARKER__";
    public static ReadOnlySpan<byte> PrefixUtf8 => "__SUBAGENT_MARKER__"u8;
    private const string ReminderOpen = "<system-reminder>";
    private const string ReminderClose = "</system-reminder>";

    public static string Strip(string text, out SubagentMarkerPayload? marker)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!TryLocateRemoval(text.AsMemory(), out marker, out int beforeLength, out int afterStart))
        {
            return text;
        }

        ReadOnlySpan<char> before = text.AsSpan(0, beforeLength);
        ReadOnlySpan<char> after = text.AsSpan(afterStart);
        return before.Length > 0 && after.Length > 0
            ? string.Concat(before, "\n", after)
            : string.Concat(before, after);
    }

    /// <summary>
    /// Locates the marker and the text that survives its removal: <c>text[..beforeLength]</c> and
    /// <c>text[afterStart..]</c>, already trimmed, joined by one newline when both are non-empty.
    /// </summary>
    internal static bool TryLocateRemoval(
        ReadOnlyMemory<char> text,
        out SubagentMarkerPayload? marker,
        out int beforeLength,
        out int afterStart)
    {
        beforeLength = 0;
        afterStart = 0;
        if (!TryFind(text, out marker, out int start, out int end))
        {
            marker = null;
            return false;
        }

        ReadOnlySpan<char> span = text.Span;
        (int removalStart, int removalEnd) = FindReminderRange(span, start, end);
        beforeLength = removalStart;
        while (beforeLength > 0 && IsJsWhitespace(span[beforeLength - 1]))
        {
            beforeLength--;
        }

        afterStart = removalEnd;
        while (afterStart < span.Length && IsJsWhitespace(span[afterStart]))
        {
            afterStart++;
        }

        return true;
    }

    public static bool TryFind(string text, out SubagentMarkerPayload? marker)
    {
        marker = null;
        return TryFind(text.AsMemory(), out marker, out _, out _);
    }

    public static bool IsJsWhitespace(char value)
    {
        return value is '\u0009' or '\u000A' or '\u000B' or '\u000C' or '\u000D' or '\u0020'
            or '\u00A0' or '\u1680' or '\u2028' or '\u2029'
            or '\u202F' or '\u205F' or '\u3000' or '\uFEFF'
            || (value >= '\u2000' && value <= '\u200A');
    }

    public static string TrimEndJs(string text)
    {
        int end = text.Length;
        while (end > 0 && IsJsWhitespace(text[end - 1]))
        {
            end--;
        }

        return text[..end];
    }

    public static string TrimStartJs(string text)
    {
        int start = 0;
        while (start < text.Length && IsJsWhitespace(text[start]))
        {
            start++;
        }

        return text[start..];
    }

    private static bool TryFind(ReadOnlyMemory<char> memory, out SubagentMarkerPayload? marker, out int start, out int end)
    {
        ReadOnlySpan<char> text = memory.Span;
        marker = null;
        start = -1;
        end = -1;

        int markerIndex = text.IndexOf(Prefix.AsSpan(), StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            return false;
        }

        int jsonStart = text[(markerIndex + Prefix.Length)..].IndexOf('{');
        if (jsonStart < 0)
        {
            return false;
        }

        jsonStart += markerIndex + Prefix.Length;

        int jsonEnd = FindJsonObjectEnd(text, jsonStart);
        if (jsonEnd < 0)
        {
            return false;
        }

        try
        {
            using JsonDocument? document = ParseMarker(memory[jsonStart..jsonEnd]);
            if (document is null || document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            marker = SubagentMarkerPayload.FromObject(document.RootElement);
            start = markerIndex;
            end = jsonEnd;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static JsonDocument? ParseMarker(ReadOnlyMemory<char> json)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (ArgumentException ex) when (ex.InnerException is System.Text.EncoderFallbackException)
        {
            string? escaped = JsonWireString.EscapeUnpairedSurrogates(json.Span);
            return escaped is null ? null : JsonDocument.Parse(escaped);
        }
    }

    private static (int Start, int End) FindReminderRange(ReadOnlySpan<char> text, int markerStart, int markerEnd)
    {
        // The open tag must end at or before the marker's first character.
        int reminderStart = markerStart > 0
            ? text[..(markerStart + 1)].LastIndexOf(ReminderOpen)
            : -1;
        int reminderEnd = text[markerEnd..].IndexOf(ReminderClose);
        if (reminderStart >= 0 && reminderEnd >= 0)
        {
            return (reminderStart, markerEnd + reminderEnd + ReminderClose.Length);
        }

        return (markerStart, markerEnd);
    }

    private static int FindJsonObjectEnd(ReadOnlySpan<char> text, int start)
    {
        int depth = 0;
        bool inString = false;
        bool escaped = false;

        for (int index = start; index < text.Length; index++)
        {
            char value = text[index];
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
