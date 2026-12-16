using System.Text.RegularExpressions;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>ghc-proxy's ACCOUNT_NAME_RE normalizer: trim, then ^[a-z0-9][\w.-]{0,63}$ (case-insensitive).</summary>
public static partial class AccountRoutingName
{
    public static bool TryNormalize(string value, out string normalized, out string? error)
    {
        normalized = value.Trim();
        error = null;

        if (!Pattern().IsMatch(normalized))
        {
            error =
                "Expected an account name containing only letters, numbers, dot, underscore, or hyphen, received "
                + DnsHostname.Quote(value) + ".";
            return false;
        }

        return true;
    }

    [GeneratedRegex(@"^[a-z0-9][\w.-]{0,63}$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Pattern();
}
