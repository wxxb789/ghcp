using System.Text.Json;
using Ghcp.Kernel.JsonText;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>
/// ghc-proxy's m365EndpointSchema: https on a Microsoft-owned host, no credentials, query or fragment,
/// trailing slashes removed.
/// </summary>
public static class M365EndpointSchema
{
    private const string Requirement =
        "M365 endpoints must use HTTPS on a Microsoft host without credentials, a query, or a fragment.";

    private static readonly string[] TrustedHosts =
    [
        "delve.office.com",
        "office.com",
        "microsoft.com",
    ];

    public static Uri Parse(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            throw new ConfigFieldException("expected a string endpoint URL");
        }

        if (!JsonText.TryReadString(element, out string text))
        {
            throw new ConfigFieldException("the endpoint URL is not valid UTF-16");
        }

        return Parse(text);
    }

    public static Uri Parse(string text)
    {
        string trimmed = text.Trim();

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

        return new Uri(RemoveTrailingSlashes(trimmed), UriKind.Absolute);
    }

    public static bool IsTrustedHost(string hostname)
    {
        string normalized = hostname.ToLowerInvariant();
        if (normalized.EndsWith('.'))
        {
            normalized = normalized[..^1];
        }

        foreach (string host in TrustedHosts)
        {
            if (string.Equals(normalized, host, StringComparison.Ordinal)
                || normalized.EndsWith("." + host, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    internal static string RemoveTrailingSlashes(string value)
    {
        if (value.Length > 0 && value[^1] == '\n')
        {
            return value[..^1].TrimEnd('/') + "\n";
        }

        return value.TrimEnd('/');
    }
}
