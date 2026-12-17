using System.Globalization;
using System.Text.RegularExpressions;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>ghc-proxy's parseIntArg: trim, digits only, safe integer, range.</summary>
public static partial class IntegerArguments
{
    public static bool TryParse(string raw, int minimum, int maximum, out int value)
    {
        value = 0;
        string normalized = raw.Trim();

        if (normalized.Length == 0 || !DigitsOnly().IsMatch(normalized))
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

    [GeneratedRegex(@"^[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex DigitsOnly();
}
