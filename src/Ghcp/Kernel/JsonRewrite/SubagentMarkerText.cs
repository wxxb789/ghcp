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
        if (!TryFind(text, out marker, out int start, out int end))
        {
            marker = null;
            return text;
        }

        (int removalStart, int removalEnd) = FindReminderRange(text, start, end);
        string before = TrimEndJs(text[..removalStart]);
        string after = TrimStartJs(text[removalEnd..]);
        return before.Length > 0 && after.Length > 0 ? before + "\n" + after : before + after;
    }

    public static bool TryFind(string text, out SubagentMarkerPayload? marker)
    {
        marker = null;
        return TryFind(text, out marker, out _, out _);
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

    private static bool TryFind(string text, out SubagentMarkerPayload? marker, out int start, out int end)
    {
        marker = null;
        start = -1;
        end = -1;

        int markerIndex = text.IndexOf(Prefix, StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            return false;
        }

        int jsonStart = text.IndexOf('{', markerIndex + Prefix.Length);
        if (jsonStart < 0)
        {
            return false;
        }

        int jsonEnd = FindJsonObjectEnd(text, jsonStart);
        if (jsonEnd < 0)
        {
            return false;
        }

        try
        {
            using JsonDocument? document = ParseMarker(text.AsMemory(jsonStart, jsonEnd - jsonStart));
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

    private static (int Start, int End) FindReminderRange(string text, int markerStart, int markerEnd)
    {
        int reminderStart = markerStart > 0
            ? text.LastIndexOf(ReminderOpen, markerStart, StringComparison.Ordinal)
            : -1;
        int reminderEnd = text.IndexOf(ReminderClose, markerEnd, StringComparison.Ordinal);
        if (reminderStart >= 0 && reminderEnd >= 0)
        {
            return (reminderStart, reminderEnd + ReminderClose.Length);
        }

        return (markerStart, markerEnd);
    }

    private static int FindJsonObjectEnd(string text, int start)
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
