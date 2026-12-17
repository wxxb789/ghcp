using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;

namespace Ghcp.TestEgress.Canary;

/// <summary>Loopback is allowed: both a TcpClient connect and an HttpClient GET must succeed.</summary>
public sealed class LoopbackCanaryTests
{
    [Test]
    [Explicit]
    public async Task TcpAndHttpSucceed()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var tcpAccept = listener.AcceptTcpClientAsync();

        using (var client = new TcpClient())
        {
            await client.ConnectAsync(IPAddress.Loopback, port);
        }

        using (var accepted = await tcpAccept)
        {
            _ = accepted.Client.RemoteEndPoint;
        }

        using var handler = new SocketsHttpHandler { UseProxy = false };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        var httpAccept = listener.AcceptTcpClientAsync();
        var bodyTask = http.GetStringAsync(new Uri("http://127.0.0.1:" + port + "/"));

        using (var accepted = await httpAccept)
        {
            await using var stream = accepted.GetStream();
            await ReadRequestAsync(stream);

            var response = Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"
            );

            await stream.WriteAsync(response);
            await stream.FlushAsync();
        }

        var body = await bodyTask;
        await Assert.That(body).IsEqualTo("ok");
    }

    private static async Task ReadRequestAsync(NetworkStream stream)
    {
        var buffer = new byte[4096];
        var received = new List<byte>();

        while (true)
        {
            var read = await stream.ReadAsync(buffer);
            await Assert.That(read).IsGreaterThan(0);
            received.AddRange(buffer.AsSpan(0, read).ToArray());

            var text = Encoding.ASCII.GetString(received.ToArray());

            if (text.Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                return;
            }
        }
    }
}
