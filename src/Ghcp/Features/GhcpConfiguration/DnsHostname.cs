using System.Net;
using System.Text.RegularExpressions;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>
/// Normalizes one `accountRouting` hostname the way ghc-proxy's normalizeDnsHostname does,
/// except that IDNA folding uses the ASCII-only fallback (delta routing-idna-ascii): a name
/// with non-ASCII characters or a percent escape is invalid.
/// </summary>
public static partial class DnsHostname
{
    private const int MaximumLength = 253;

    public static bool TryNormalize(string value, out string normalized, out string? error)
    {
        normalized = string.Empty;
        error = null;

        string trimmed = value.Trim();
        string withoutTrailingDot = trimmed.EndsWith('.') ? trimmed[..^1] : trimmed;
        // Node's domainToASCII (the WHATWG host parser) removes ASCII tab and newlines before parsing.
        string hostInput = RemoveAsciiTabAndNewline(withoutTrailingDot);

        if (hostInput.Length == 0
            || !IsAscii(hostInput)
            || hostInput.Contains('%'))
        {
            error = Describe(value);
            return false;
        }

        string host = hostInput.ToLowerInvariant();

        if (host.Length > MaximumLength || EndsInANumberOrIsIpLiteral(host) || !AllLabelsValid(host))
        {
            error = Describe(value);
            return false;
        }

        normalized = host;
        return true;
    }

    public static string Normalize(string value) =>
        TryNormalize(value, out string normalized, out string? error)
            ? normalized
            : throw new ConfigFieldException(error!);

    private static string Describe(string value) =>
        $"Expected a DNS hostname, received {Quote(value)}.";

    private static bool IsAscii(string value)
    {
        foreach (char c in value)
        {
            if (c >= 0x80)
            {
                return false;
            }
        }

        return true;
    }

    private static string RemoveAsciiTabAndNewline(string value)
    {
        if (!value.ContainsAny(['\t', '\n', '\r']))
        {
            return value;
        }

        return value.Replace("\t", string.Empty, StringComparison.Ordinal)
            .Replace("\n", string.Empty, StringComparison.Ordinal)
            .Replace("\r", string.Empty, StringComparison.Ordinal);
    }

    // WHATWG "ends in a number": the last label is an IPv4 part (decimal or 0x hex), or the host is an IP.
    private static bool EndsInANumberOrIsIpLiteral(string host)
    {
        string lastLabel = host[(host.LastIndexOf('.') + 1)..];

        if (DigitsOnly().IsMatch(lastLabel) || HexNumber().IsMatch(lastLabel))
        {
            return true;
        }

        return IPAddress.TryParse(host, out _);
    }

    private static bool AllLabelsValid(string host)
    {
        foreach (string label in host.Split('.'))
        {
            if (!Label().IsMatch(label))
            {
                return false;
            }
        }

        return true;
    }

    internal static string Quote(string value) => "\"" + value + "\"";

    [GeneratedRegex(@"^[0-9]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex DigitsOnly();

    [GeneratedRegex(@"^0[xX][0-9a-fA-F]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex HexNumber();

    [GeneratedRegex(@"^(?!-)[a-z0-9-]{1,63}(?<!-)\z", RegexOptions.CultureInvariant)]
    private static partial Regex Label();
}
