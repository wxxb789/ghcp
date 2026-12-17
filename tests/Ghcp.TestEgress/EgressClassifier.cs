using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace Ghcp.TestEgress;

/// <summary>
/// The whole policy: a connect is allowed only to a loopback peer or over a unix socket; a DNS lookup is
/// allowed only for <c>localhost</c>, <c>*.localhost</c> and loopback IP literals. There is no allowlist.
/// </summary>
public static class EgressClassifier
{
    public const string SocketsSource = "Experimental.System.Net.Sockets";
    public const string NameResolutionSource = "Experimental.System.Net.NameResolution";

    public const string ConnectOperation = SocketsSource + ".Connect";
    public const string DnsOperation = NameResolutionSource + ".DnsLookup";

    /// <summary>The runtime activity an <see cref="System.Diagnostics.Activity"/> belongs to, if any.</summary>
    public static EgressKind? KindOf(System.Diagnostics.Activity activity)
    {
        var operation = activity.OperationName;

        if (operation.EndsWith(".Connect", StringComparison.Ordinal))
        {
            return EgressKind.Connect;
        }

        if (operation.EndsWith(".DnsLookup", StringComparison.Ordinal))
        {
            return EgressKind.Dns;
        }

        return null;
    }

    /// <summary>Classifies a stopped activity from its stop tags.</summary>
    public static EgressViolation? Stopped(System.Diagnostics.Activity activity, string test, double elapsedMs)
    {
        return KindOf(activity) switch
        {
            EgressKind.Connect => Connect(
                test,
                Tag(activity, "network.transport"),
                Tag(activity, "network.peer.address"),
                PeerPort(activity),
                Tag(activity, "error.type"),
                elapsedMs
            ),
            EgressKind.Dns => Dns(test, Tag(activity, "dns.question.name"), Tag(activity, "error.type"), elapsedMs),
            _ => null,
        };
    }

    /// <summary>
    /// Classifies an activity that is still running (the exit scan). The runtime sets the peer tags on the
    /// live activity right after the start callback returns, so they are readable at process exit; an
    /// activity without a target tag is unknown and is never allowed.
    /// </summary>
    public static EgressViolation? InFlight(System.Diagnostics.Activity activity, string test, double elapsedMs)
    {
        return KindOf(activity) switch
        {
            EgressKind.Connect when Tag(activity, "network.peer.address") is null => Unknown(test, elapsedMs),
            EgressKind.Dns when Tag(activity, "dns.question.name") is null => Unknown(test, elapsedMs),
            _ => Stopped(activity, test, elapsedMs),
        };
    }

    /// <summary>A connect is a violation unless it is a unix socket or its peer is a loopback address.</summary>
    public static EgressViolation? Connect(
        string test,
        string? transport,
        string? address,
        int port,
        string? error,
        double elapsedMs
    )
    {
        var normalized = NormalizeAddress(address);

        if (string.Equals(transport, "unix", StringComparison.Ordinal))
        {
            return null;
        }

        if (
            !string.IsNullOrEmpty(normalized)
            && IPAddress.TryParse(normalized, out var peer)
            && IPAddress.IsLoopback(peer)
        )
        {
            return null;
        }

        return new EgressViolation(test, EgressKind.Connect, transport, normalized, port, null, error, elapsedMs);
    }

    /// <summary>A DNS lookup is a violation unless the name is localhost or a loopback IP literal.</summary>
    public static EgressViolation? Dns(string test, string? name, string? error, double elapsedMs)
    {
        if (IsLoopbackName(name))
        {
            return null;
        }

        return new EgressViolation(test, EgressKind.Dns, "dns", null, 0, name, error, elapsedMs);
    }

    /// <summary>
    /// The runtime reports an IPv4 peer as a v4-mapped IPv6 address (<c>::ffff:192.0.2.1</c>). The report
    /// and the EGRESS line carry the IPv4 form, so evidence is not platform dependent.
    /// </summary>
    public static string? NormalizeAddress(string? address)
    {
        if (string.IsNullOrEmpty(address))
        {
            return address;
        }

        return IPAddress.TryParse(address, out var parsed) && parsed.IsIPv4MappedToIPv6
            ? parsed.MapToIPv4().ToString()
            : address;
    }

    public static bool IsLoopbackName(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        if (
            name.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
        )
        {
            return true;
        }

        return IPAddress.TryParse(name, out var literal) && IPAddress.IsLoopback(literal);
    }

    private static EgressViolation Unknown(string test, double elapsedMs) =>
        new(test, EgressKind.Pending, "pending", "unknown, never completed", 0, null, null, elapsedMs);

    private static string? Tag(System.Diagnostics.Activity activity, string key)
    {
        var value = activity.GetTagItem(key);

        return value switch
        {
            null => null,
            string text => text,
            _ => Convert.ToString(value, CultureInfo.InvariantCulture),
        };
    }

    public static int PeerPort(System.Diagnostics.Activity activity)
    {
        var value = activity.GetTagItem("network.peer.port");

        return value switch
        {
            int port => port,
            long port => (int)port,
            string text when int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) => port,
            _ => 0,
        };
    }
}
