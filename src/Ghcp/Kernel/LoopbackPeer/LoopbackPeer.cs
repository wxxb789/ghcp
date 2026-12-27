using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Ghcp.Kernel.LoopbackPeer;

/// <summary>
/// The pure loopback predicate shared by the operator-route guard (and, later, the dashboard and M365
/// gates): 127.0.0.0/8, ::1 and IPv4-mapped ::ffff:127.x.y.z. No address (null) is not loopback.
/// </summary>
public static class LoopbackPeer
{
    public static bool IsLoopback(IPAddress? address)
    {
        if (address is null)
        {
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return IPAddress.IsLoopback(address);
        }

        return IPAddress.IPv6Loopback.Equals(address);
    }

    /// <summary>
    /// Whether a textual address is loopback: 127.0.0.0/8, ::1 or IPv4-mapped ::ffff:127.x.y.z.
    /// </summary>
    public static bool IsLoopbackAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return false;
        }

        string normalized = NormalizeHostText(address);
        if (normalized == "::1")
        {
            return true;
        }

        return IPAddress.TryParse(normalized, out IPAddress? parsed) && IsLoopback(parsed);
    }

    /// <summary>
    /// Whether a request Host/Origin hostname names this machine: <c>localhost</c>, any
    /// <c>*.localhost</c> name, or a loopback IP literal. <c>0.0.0.0</c> is deliberately not loopback.
    /// </summary>
    public static bool IsLoopbackHostname(string? rawHostname)
    {
        if (string.IsNullOrWhiteSpace(rawHostname))
        {
            return false;
        }

        string normalized = NormalizeHostText(rawHostname);
        if (normalized.Length == 0)
        {
            return false;
        }

        return normalized == "localhost"
            || normalized.EndsWith(".localhost", StringComparison.Ordinal)
            || IsLoopbackAddress(normalized);
    }

    private static string NormalizeHostText(string value)
    {
        string text = StripWhitespaceControls(value);
        text = PercentDecode(text);
        text = text.ToLowerInvariant();
        if (text.StartsWith('[') && text.EndsWith(']') && text.Length > 2)
        {
            text = text[1..^1];
        }

        if (text.EndsWith('.') && text.Length > 1)
        {
            text = text[..^1];
        }

        return text;
    }

    private static string StripWhitespaceControls(string value) =>
        value.ContainsAny(['\t', '\n', '\r'])
            ? value.Replace("\t", string.Empty, StringComparison.Ordinal)
                .Replace("\n", string.Empty, StringComparison.Ordinal)
                .Replace("\r", string.Empty, StringComparison.Ordinal)
            : value;

    private static string PercentDecode(string value)
    {
        if (!value.Contains('%'))
        {
            return value;
        }

        var bytes = new List<byte>(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '%' && i + 2 < value.Length
                && TryHex(value[i + 1], out int high) && TryHex(value[i + 2], out int low))
            {
                bytes.Add((byte)((high << 4) | low));
                i += 2;
            }
            else if (value[i] <= 0x7f)
            {
                bytes.Add((byte)value[i]);
            }
            else
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(value[i].ToString()));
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
}
