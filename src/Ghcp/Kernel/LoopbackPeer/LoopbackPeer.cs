using System.Net;
using System.Net.Sockets;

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
            return address.GetAddressBytes()[0] == 127;
        }

        return IPAddress.IPv6Loopback.Equals(address);
    }
}
