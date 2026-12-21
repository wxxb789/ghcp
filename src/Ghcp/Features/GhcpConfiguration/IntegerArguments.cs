using System.Globalization;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>ghc-proxy's parseIntArg: trim, digits only, safe integer, range.</summary>
public static class IntegerArguments
{
    public static bool TryParse(string raw, int minimum, int maximum, out int value)
    {
        value = 0;
        string normalized = raw.Trim();

        if (!IsDigitsOnly(normalized))
        {
            return false;
        }

        if (!long.TryParse(normalized, NumberStyles.None, CultureInfo.InvariantCulture, out long parsed)
            || parsed > 9_007_199_254_740_991L
            || parsed < minimum
            || parsed > maximum)
        {
            return false;
        }

        value = (int)parsed;
        return true;
    }

    internal static bool IsDigitsOnly(string value)
    {
        if (value.Length > 0 && value[^1] == '\n')
        {
            value = value[..^1];
        }

        if (value.Length == 0)
        {
            return false;
        }

        for (int i = 0; i < value.Length; i++)
        {
            if (!char.IsAsciiDigit(value[i]))
            {
                return false;
            }
        }

        return true;
    }
}
