namespace Ghcp.Features.RequestActivity;

/// <summary>Normalizes ghcp effect strings into catalog ids and bounded dynamic ids with counts.</summary>
public static class RequestEffectNormalizer
{
    public static IReadOnlyDictionary<string, int> NormalizeAll(IEnumerable<string> rawEffects)
    {
        ArgumentNullException.ThrowIfNull(rawEffects);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string raw in rawEffects)
        {
            if (TryNormalize(raw, out string? id, out int count))
            {
                counts[id!] = counts.GetValueOrDefault(id!) + count;
            }
        }

        return counts;
    }

    public static bool TryNormalize(string? raw, out string? id, out int count)
    {
        id = null;
        count = 0;
        if (string.IsNullOrEmpty(raw))
        {
            return false;
        }

        int colon = raw.IndexOf(':');
        if (colon > 0)
        {
            string head = raw[..colon];
            string suffix = raw[(colon + 1)..];
            if (RequestEffectCatalog.IsCatalogId(head))
            {
                if (head == "chat.max_tokens_renamed")
                {
                    return false;
                }

                if (!TryPositiveInt(suffix, out count))
                {
                    return false;
                }

                id = MapCatalogId(head);
                return true;
            }
        }
        else if (RequestEffectCatalog.IsCatalogId(raw))
        {
            if (raw == "chat.max_tokens_renamed")
            {
                return false;
            }

            id = MapCatalogId(raw);
            count = 1;
            return true;
        }

        if (IsGhcpOnlyEffect(raw))
        {
            id = raw;
            count = 1;
            return true;
        }

        return false;
    }

    private static bool IsGhcpOnlyEffect(string raw)
    {
        if (!IsValidEffectId(raw))
        {
            return false;
        }

        if (raw.StartsWith("lossy_field_ignored:", StringComparison.Ordinal))
        {
            return true;
        }

        if (raw.StartsWith("deprecated_field_upgraded:", StringComparison.Ordinal))
        {
            return true;
        }

        if (raw.StartsWith("lossy_", StringComparison.Ordinal)
            || raw is "stream_upstream_failed" or "stream_frame_unprojectable"
                or "chat.max_completion_tokens_defaulted"
                or "responses.chat_translation_lossy")
        {
            return true;
        }

        return false;
    }

    internal static bool IsValidEffectId(string? raw)
    {
        if (string.IsNullOrEmpty(raw) || raw.Length > RequestActivityLimits.MaxDynamicEffectLength)
        {
            return false;
        }

        int index = 0;
        char first = raw[0];
        if (first is < 'a' or > 'z')
        {
            return false;
        }

        index++;
        while (index < raw.Length && IsHeadCharacter(raw[index]))
        {
            index++;
        }

        if (index == raw.Length)
        {
            return true;
        }

        if (raw[index] != ':')
        {
            return false;
        }

        index++;
        if (index == raw.Length)
        {
            return false;
        }

        for (; index < raw.Length; index++)
        {
            if (!IsSuffixCharacter(raw[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsHeadCharacter(char c) =>
        c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '.' or '-';

    private static bool IsSuffixCharacter(char c) =>
        c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9'
            or '_' or '*' or '[' or ']' or '.' or '-';

    private static string MapCatalogId(string id) =>
        id == "chat.max_tokens_defaulted" ? "chat.max_completion_tokens_defaulted" : id;

    private static bool TryPositiveInt(string text, out int value)
    {
        value = 0;
        if (text.Length == 0)
        {
            return false;
        }

        long parsed = 0;
        foreach (char c in text)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }

            parsed = parsed * 10 + (c - '0');
            if (parsed > int.MaxValue)
            {
                return false;
            }
        }

        if (parsed <= 0)
        {
            return false;
        }

        value = (int)parsed;
        return true;
    }
}
