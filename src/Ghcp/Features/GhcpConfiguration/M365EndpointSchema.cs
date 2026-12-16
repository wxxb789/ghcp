using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>
/// ghc-proxy's m365EndpointSchema: https on a Microsoft-owned host, no credentials, query or fragment,
/// trailing slashes removed.
/// </summary>
public static partial class M365EndpointSchema
{
    private const string Requirement =
        "M365 endpoints must use HTTPS on a Microsoft host without credentials, a query, or a fragment.";

    private static readonly string[] TrustedHosts =
    [
        "delve.office.com",
        "office.com",
        "microsoft.com",
    ];

    private static readonly string[] TrustedSuffixes =
    [
        ".delve.office.com",
        ".office.com",
        ".microsoft.com",
    ];

    public static Uri Parse(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            throw new ConfigFieldException("expected a string endpoint URL");
        }

        string? text = element.GetString();
        string trimmed = (text ?? string.Empty).Trim();

        if (trimmed.Length == 0
            || !Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? parsed)
            || parsed.Scheme != Uri.UriSchemeHttps
            || parsed.UserInfo.Length > 0
            || trimmed.Contains('?', StringComparison.Ordinal)
            || trimmed.Contains('#', StringComparison.Ordinal)
            || !IsTrustedHost(parsed.Host))
        {
            throw new ConfigFieldException(Requirement);
        }

        return new Uri(TrailingSlashes().Replace(trimmed, string.Empty), UriKind.Absolute);
    }

    public static bool IsTrustedHost(string hostname)
    {
        string normalized = hostname.ToLowerInvariant();
        if (normalized.EndsWith('.'))
        {
            normalized = normalized[..^1];
        }

        foreach (string exact in TrustedHosts)
        {
            if (string.Equals(normalized, exact, StringComparison.Ordinal))
            {
                return true;
            }
        }

        foreach (string suffix in TrustedSuffixes)
        {
            if (normalized.EndsWith(suffix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"/+$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingSlashes();
}
