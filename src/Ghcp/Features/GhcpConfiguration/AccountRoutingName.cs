using System.Buffers;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>
/// ghc-proxy's ACCOUNT_NAME_RE normalizer: trim, then ^[a-z0-9][\w.-]{0,63}$ (case-insensitive).
/// JS \w is ASCII-only and $ is strict end-of-input, so the pattern spells both classes out and uses \z.
/// </summary>
public static class AccountRoutingName
{
    private static readonly SearchValues<char> NameCharacters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_.-");

    public static bool TryNormalize(string value, out string normalized, out string? error)
    {
        normalized = value.Trim();
        error = null;

        if (!IsValidName(normalized))
        {
            error =
                "Expected an account name containing only letters, numbers, dot, underscore, or hyphen, received "
                + DnsHostname.Quote(value) + ".";
            return false;
        }

        return true;
    }

    internal static bool IsValidName(string value)
    {
        if (value.Length is < 1 or > 64 || !char.IsAsciiLetterOrDigit(value[0]))
        {
            return false;
        }

        for (int i = 1; i < value.Length; i++)
        {
            if (!NameCharacters.Contains(value[i]))
            {
                return false;
            }
        }

        return true;
    }
}
