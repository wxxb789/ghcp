namespace Ghcp.Features.GitHubEnterpriseDomain;

/// <summary>
/// Normalizes one GitHub Enterprise Cloud domain (<c>src/clients/ghe-domain.ts:14-35</c>) with the
/// ASCII-only hostname fallback (delta <c>routing-idna-ascii</c> extended to GHE).
/// </summary>
public static class GheDomainNormalizer
{
    public const string Suffix = ".ghe.com";

    public static string Normalize(string input)
    {
        ArgumentNullException.ThrowIfNull(input);

        string trimmed = TrimEcmaScriptWhitespace(input);
        if (trimmed.Length == 0)
        {
            throw new GheDomainException("GHE domain must not be empty");
        }

        string urlText = trimmed.Contains("://", StringComparison.Ordinal) ? trimmed : "https://" + trimmed;
        string rawHost = ExtractAuthorityHost(urlText);
        if (ContainsNonAsciiOrPercent(rawHost))
        {
            throw new GheDomainException($"Invalid GHE domain: {trimmed}");
        }

        if (!Uri.TryCreate(urlText, UriKind.Absolute, out Uri? uri) || string.IsNullOrEmpty(uri.Host))
        {
            throw new GheDomainException($"Invalid GHE domain: {trimmed}");
        }

        string domain = uri.Host.ToLowerInvariant();
        if (!domain.EndsWith(Suffix, StringComparison.Ordinal) || string.Equals(domain, Suffix[1..], StringComparison.Ordinal))
        {
            throw new GheDomainException($"GHE domain must end with {Suffix} (got \"{domain}\")");
        }

        return domain;
    }

    private static string ExtractAuthorityHost(string urlText)
    {
        int scheme = urlText.IndexOf("://", StringComparison.Ordinal);
        int start = scheme < 0 ? 0 : scheme + 3;
        int end = urlText.Length;
        for (int i = start; i < urlText.Length; i++)
        {
            if (urlText[i] is '/' or '?' or '#')
            {
                end = i;
                break;
            }
        }

        string authority = urlText[start..end];
        int at = authority.LastIndexOf('@');
        if (at >= 0)
        {
            authority = authority[(at + 1)..];
        }

        if (authority.StartsWith('['))
        {
            int close = authority.IndexOf(']');
            return close >= 0 ? authority[..(close + 1)] : authority;
        }

        int colon = authority.LastIndexOf(':');
        return colon >= 0 ? authority[..colon] : authority;
    }

    private static bool ContainsNonAsciiOrPercent(string value)
    {
        foreach (char c in value)
        {
            if (c >= 0x80 || c == '%')
            {
                return true;
            }
        }

        return false;
    }

    private static string TrimEcmaScriptWhitespace(string value)
    {
        int start = 0;
        int end = value.Length - 1;
        while (start <= end && IsEcmaScriptWhiteSpace(value[start]))
        {
            start++;
        }

        while (end >= start && IsEcmaScriptWhiteSpace(value[end]))
        {
            end--;
        }

        return start > end ? string.Empty : value[start..(end + 1)];
    }

    private static bool IsEcmaScriptWhiteSpace(char c) => c switch
    {
        '\u0009' or '\u000B' or '\u000C' or '\u0020' or '\u00A0' or '\uFEFF' => true,
        '\u000A' or '\u000D' or '\u2028' or '\u2029' => true,
        '\u1680' or (>= '\u2000' and <= '\u200A') or '\u202F' or '\u205F' or '\u3000' => true,
        _ => false,
    };
}
