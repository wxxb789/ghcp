using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace Ghcp.TestEgress.Canary;

/// <summary>
/// The one allowed non-loopback attempt in the repository: a SYN to TEST-NET-1, which is never routed.
/// The 500 ms bound keeps a hung connect from outliving the test; the detector judges the attempt either way.
/// </summary>
public sealed class TestNetCanaryTests
{
    private const string Address = "192.0.2.1";
    private const int Port = 9;
    private static readonly TimeSpan Bound = TimeSpan.FromMilliseconds(500);

    [Test]
    [Explicit]
    public async Task RawSocketConnectFails()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        using var cancellation = new CancellationTokenSource(Bound, TimeProvider.System);

        var error = await ExpectedFailure.Capture(
            () => socket.ConnectAsync(new IPEndPoint(IPAddress.Parse(Address), Port), cancellation.Token).AsTask()
        );

        ExpectedFailure.AssertConnectFailure(error);
    }

    [Test]
    [Explicit]
    public async Task TcpClientConnectFails()
    {
        using var client = new TcpClient();
        using var cancellation = new CancellationTokenSource(Bound, TimeProvider.System);

        var error = await ExpectedFailure.Capture(
            () => client.ConnectAsync(Address, Port, cancellation.Token).AsTask()
        );

        ExpectedFailure.AssertConnectFailure(error);
    }

    [Test]
    [Explicit]
    public async Task HttpClientConnectFails()
    {
        using var handler = new SocketsHttpHandler { UseProxy = false, ConnectTimeout = Bound };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(2) };

        var error = await ExpectedFailure.Capture(() => http.GetAsync(new Uri("http://" + Address + ":" + Port + "/")));

        ExpectedFailure.AssertConnectFailure(error);
    }
}
