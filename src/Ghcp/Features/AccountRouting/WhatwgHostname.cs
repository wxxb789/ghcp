using System.Net;
using System.Text;

namespace Ghcp.Features.AccountRouting;

/// <summary>
/// WHATWG <c>URL.hostname</c> serialization for the request authority host: percent-decoding,
/// ASCII lowercasing, IPv6 bracket preservation and the WHATWG IPv4 host parser. Kestrel exposes
/// the raw authority, so the selection middleware canonicalizes before the <c>127.0.0.1</c> alias
/// check (ghc-proxy uses <c>new URL(request.url).hostname</c>). Percent escapes are decoded here,
/// as <c>URL.hostname</c> does, before the resolver's ASCII-only DNS fallback runs.
/// </summary>
public static class WhatwgHostname
{
    public static string Canonicalize(string? rawHost)
    {
        if (string.IsNullOrEmpty(rawHost))
        {
            return string.Empty;
        }

        string host = StripTabAndNewline(rawHost);
        if (host.StartsWith('['))
        {
            return CanonicalizeIpv6(host);
        }

        host = DecodePercent(host);
        host = AsciiLowercase(host);
        if (EndsInANumber(host) && TryParseIpv4(host, out string ipv4))
        {
            return ipv4;
        }

        return host;
    }

    private static string StripTabAndNewline(string value)
    {
        if (!value.ContainsAny(['\t', '\n', '\r']))
        {
            return value;
        }

        return value.Replace("\t", string.Empty, StringComparison.Ordinal)
            .Replace("\n", string.Empty, StringComparison.Ordinal)
            .Replace("\r", string.Empty, StringComparison.Ordinal);
    }

    private static string CanonicalizeIpv6(string host)
    {
        if (!host.EndsWith(']'))
        {
            return AsciiLowercase(host);
        }

        string inner = host[1..^1];
        return IPAddress.TryParse(inner, out IPAddress? address) && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
            ? "[" + address.ToString().ToLowerInvariant() + "]"
            : AsciiLowercase(host);
    }

    private static string DecodePercent(string host)
    {
        if (!host.Contains('%'))
        {
            return host;
        }

        var bytes = new List<byte>(host.Length);
        for (int i = 0; i < host.Length; i++)
        {
            if (host[i] == '%' && i + 2 < host.Length && TryHex(host[i + 1], out int high) && TryHex(host[i + 2], out int low))
            {
                bytes.Add((byte)((high << 4) | low));
                i += 2;
            }
            else if (host[i] <= 0x7f)
            {
                bytes.Add((byte)host[i]);
            }
            else
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(host[i].ToString()));
            }
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private static bool TryHex(char c, out int value)
    {
        if (char.IsAsciiDigit(c))
        {
            value = c - '0';
            return true;
        }

        if (c is >= 'a' and <= 'f')
        {
            value = c - 'a' + 10;
            return true;
        }

        if (c is >= 'A' and <= 'F')
        {
            value = c - 'A' + 10;
            return true;
        }

        value = 0;
        return false;
    }

    private static string AsciiLowercase(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            builder.Append(c is >= 'A' and <= 'Z' ? (char)(c + ('a' - 'A')) : c);
        }

        return builder.ToString();
    }

    private static bool EndsInANumber(string host)
    {
        string trimmed = host.EndsWith('.') && host.Length > 1 ? host[..^1] : host;
        if (trimmed.Length == 0)
        {
            return false;
        }

        int dot = trimmed.LastIndexOf('.');
        string last = dot < 0 ? trimmed : trimmed[(dot + 1)..];
        if (last.Length == 0)
        {
            return false;
        }

        if (AllDigits(last))
        {
            return true;
        }

        return last.Length >= 2
            && last.StartsWith("0x", StringComparison.Ordinal)
            && last[2..].All(char.IsAsciiHexDigit);
    }

    private static bool AllDigits(string value)
    {
        foreach (char c in value)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryParseIpv4(string host, out string ipv4)
    {
        ipv4 = string.Empty;
        string input = host.EndsWith('.') && host.Length > 1 ? host[..^1] : host;
        string[] parts = input.Split('.');
        if (parts.Length is 0 or > 4)
        {
            return false;
        }

        var numbers = new ulong[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0)
            {
                return false;
            }

            if (!TryParseIpv4Number(parts[i], out numbers[i]))
            {
                return false;
            }
        }

        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (numbers[i] > 255)
            {
                return false;
            }
        }

        int remainingBytes = 5 - parts.Length;
        ulong limit = remainingBytes >= 4 ? 0x1_0000_0000UL : 1UL << (8 * remainingBytes);
        if (numbers[^1] >= limit)
        {
            return false;
        }

        ulong value = numbers[^1];
        for (int i = 0; i < parts.Length - 1; i++)
        {
            value += numbers[i] << (8 * (3 - i));
        }

        ipv4 = $"{(byte)(value >> 24)}.{(byte)(value >> 16)}.{(byte)(value >> 8)}.{(byte)value}";
        return true;
    }

    private static bool TryParseIpv4Number(string part, out ulong number)
    {
        number = 0;
        if (part.Length == 0)
        {
            return false;
        }

        int radix;
        string digits = part;
        if (part.StartsWith("0x", StringComparison.Ordinal))
        {
            radix = 16;
            digits = part[2..];
        }
        else if (part.Length >= 2 && part[0] == '0')
        {
            radix = 8;
            digits = part[1..];
        }
        else
        {
            radix = 10;
        }

        if (digits.Length == 0)
        {
            number = 0;
            return true;
        }

        ulong value = 0;
        foreach (char c in digits)
        {
            int digit = c switch
            {
                >= '0' and <= '9' => c - '0',
                >= 'a' and <= 'f' => c - 'a' + 10,
                >= 'A' and <= 'F' => c - 'A' + 10,
                _ => -1,
            };
            if (digit < 0 || digit >= radix)
            {
                return false;
            }

            if (value > (ulong.MaxValue - (ulong)digit) / (ulong)radix)
            {
                return false;
            }

            value = (value * (ulong)radix) + (ulong)digit;
        }

        number = value;
        return true;
    }
}
