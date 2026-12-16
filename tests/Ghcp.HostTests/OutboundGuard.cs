using System.Net;
using System.Net.Sockets;
using Ghcp.Kernel.LoopbackPeer;

namespace Ghcp.HostTests;

/// <summary>
/// Test-only outbound hook: every real sockets client created in HostTests gets this ConnectCallback, so a test
/// that accidentally targets a non-loopback host fails before DNS resolution or connection.
/// </summary>
public static class OutboundGuard
{
    public const string Marker = "test outbound guard blocked non-loopback destination";

    public static void Configure(SocketsHttpHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        handler.ConnectCallback = ConnectAsync;
    }

    public static bool IsLoopbackDestination(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(host, out IPAddress? address) && LoopbackPeer.IsLoopback(address));

    private static async ValueTask<Stream> ConnectAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        DnsEndPoint endpoint = context.DnsEndPoint;
        if (!IsLoopbackDestination(endpoint.Host))
        {
            throw new InvalidOperationException($"{Marker}: {endpoint.Host}:{endpoint.Port}");
        }

        IPAddress address = IPAddress.TryParse(endpoint.Host, out IPAddress? parsed)
            ? parsed
            : IPAddress.Loopback;
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
        };

        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, endpoint.Port), cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
