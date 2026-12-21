using System.Buffers;
using System.Net;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>
/// Normalizes one `accountRouting` hostname the way ghc-proxy's normalizeDnsHostname does,
/// except that IDNA folding uses the ASCII-only fallback (delta routing-idna-ascii): a name
/// with non-ASCII characters or a percent escape is invalid.
/// </summary>
public static class DnsHostname
{
    private const int MaximumLength = 253;

    private static readonly SearchValues<char> LabelCharacters =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyz0123456789-");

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

        if (IsDigitsOnly(lastLabel) || IsHexNumber(lastLabel))
        {
            return true;
        }

        return IPAddress.TryParse(host, out _);
    }

    private static bool AllLabelsValid(string host)
    {
        foreach (string label in host.Split('.'))
        {
            if (!IsValidLabel(label))
            {
                return false;
            }
        }

        return true;
    }

    internal static string Quote(string value) => "\"" + value + "\"";

    internal static bool IsDigitsOnly(string value)
    {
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

    internal static bool IsHexNumber(string value)
    {
        if (value.Length < 2 || value[0] != '0' || (value[1] != 'x' && value[1] != 'X'))
        {
            return false;
        }

        for (int i = 2; i < value.Length; i++)
        {
            if (!char.IsAsciiHexDigit(value[i]))
            {
                return false;
            }
        }

        return true;
    }

    internal static bool IsValidLabel(string value)
    {
        if (value.Length is < 1 or > 63 || value[0] == '-' || value[^1] == '-')
        {
            return false;
        }

        for (int i = 0; i < value.Length; i++)
        {
            if (!LabelCharacters.Contains(value[i]))
            {
                return false;
            }
        }

        return true;
    }
}
