using System.Net;
using System.Net.Sockets;
using System.Text;
using Ghcp.MockUpstream;

namespace Ghcp.HostTests;

public sealed class Socks5StubTests
{
    [Test]
    [Arguments("10.0.0.1", 1)]
    [Arguments("example.test", 3)]
    [Arguments("127.0.0.2", 1)]
    [Arguments("2001:db8::1", 4)]
    [Timeout(10_000)]
    public async Task RejectsEveryNonAllowlistedDestinationWithoutRelaying(string host, int addressType, CancellationToken ct)
    {
        await using var fixture = new UpstreamTransportFixture();
        await using MockConnectProxy proxy = MockConnectProxy.Start(0, fixture.ProxyLog);
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxy.Port, ct);
        NetworkStream stream = client.GetStream();
        byte[] reply = await ConnectAsync(stream, host, addressType, 443, ct);

        await Assert.That(reply.SequenceEqual(Convert.FromHexString("05020001000000000000"))).IsTrue();
        string authority = addressType == 4 ? $"[{host}]:443" : $"{host}:443";
        await Assert.That(proxy.Entries.SequenceEqual(new[]
        {
            new MockProxyEntry("SOCKS5", authority, null, GreetingHex: "050100", AddressType: (byte)addressType),
        })).IsTrue();
        await Assert.That(proxy.SocksRelayCount).IsEqualTo(0);
    }

    [Test]
    [Arguments("socks")]
    [Arguments("connect")]
    [Timeout(10_000)]
    public async Task RelaysToLoopbackOverTheSamePort(string protocol, CancellationToken ct)
    {
        await using var fixture = new UpstreamTransportFixture();
        await using MockConnectProxy proxy = MockConnectProxy.Start(0, fixture.ProxyLog);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxy.Port, ct);
        NetworkStream stream = client.GetStream();
        string target = $"localhost:{port}";
        if (protocol == "socks")
        {
            byte[] reply = await ConnectAsync(stream, "localhost", 3, port, ct);
            await Assert.That(reply.SequenceEqual(Convert.FromHexString("05000001000000000000"))).IsTrue();
        }
        else
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT {target} HTTP/1.1\r\nHost: {target}\r\n\r\n"), ct);
            byte[] expected = "HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray();
            byte[] actual = new byte[expected.Length];
            await stream.ReadExactlyAsync(actual, ct);
            await Assert.That(actual.SequenceEqual(expected)).IsTrue();
        }

        using TcpClient relay = await listener.AcceptTcpClientAsync(ct);
        byte[] payload = [0x61, 0x62, 0x63];
        await stream.WriteAsync(payload, ct);
        byte[] forwarded = new byte[payload.Length];
        await relay.GetStream().ReadExactlyAsync(forwarded, ct);
        await Assert.That(forwarded.SequenceEqual(payload)).IsTrue();
        var entry = protocol == "socks"
            ? new MockProxyEntry("SOCKS5", target, null, GreetingHex: "050100", AddressType: 3)
            : new MockProxyEntry("CONNECT", target, null);
        await Assert.That(proxy.Entries.SequenceEqual(new[] { entry })).IsTrue();
        await Assert.That(proxy.SocksRelayCount).IsEqualTo(protocol == "socks" ? 1 : 0);
    }

    [Test]
    [Timeout(10_000)]
    public async Task SilentSocketIsClosedWithoutLoggingOrRelaying(CancellationToken ct)
    {
        await using var fixture = new UpstreamTransportFixture();
        var clock = new ObservingFakeTimeProvider(DateTimeOffset.UnixEpoch);
        await using MockConnectProxy proxy = MockConnectProxy.Start(0, fixture.ProxyLog, timeProvider: clock);
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxy.Port, ct);
        Task<int> closed = client.GetStream().ReadAsync(new byte[1], ct).AsTask();
        await clock.WaitForTimerAsync(TimeSpan.FromSeconds(5), 0).WaitAsync(ct);
        clock.Advance(TimeSpan.FromMilliseconds(4999));
        await Assert.That(closed.IsCompleted).IsFalse();
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await Assert.That(await closed).IsEqualTo(0);
        await Assert.That(proxy.Entries.Count).IsEqualTo(0);
        await Assert.That(proxy.SocksRelayCount).IsEqualTo(0);
    }

    private static async Task<byte[]> ConnectAsync(Stream stream, string host, int addressType, int port, CancellationToken ct)
    {
        await stream.WriteAsync(new byte[] { 5, 1, 0 }, ct);
        byte[] selection = new byte[2];
        await stream.ReadExactlyAsync(selection, ct);
        await Assert.That(selection.SequenceEqual(new byte[] { 5, 0 })).IsTrue();
        byte[] address = addressType == 3
            ? [(byte)host.Length, .. Encoding.ASCII.GetBytes(host)]
            : IPAddress.Parse(host).GetAddressBytes();
        byte[] request = [5, 1, 0, (byte)addressType, .. address, (byte)(port >> 8), (byte)port];
        await stream.WriteAsync(request, ct);
        byte[] reply = new byte[10];
        await stream.ReadExactlyAsync(reply, ct);
        return reply;
    }
}
