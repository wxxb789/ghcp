using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Features.UpstreamDispatch;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

public sealed class CopilotHttpClientDrainTests
{
    [Test, Timeout(10_000)]
    public async Task ProductCopilotHandlerNeverDrainsAnUnreadResponse(CancellationToken ct)
    {
        using ServiceProvider provider = CreateProvider();
        IHttpMessageHandlerFactory factory = provider.GetRequiredService<IHttpMessageHandlerFactory>();
        using HttpMessageHandler handler = factory.CreateHandler(CopilotHttpClientSetup.ClientName);

        // A disposed response must abort its connection instead of draining in the background,
        // because the admission slot is released as soon as the response is torn down.
        SocketsHttpHandler sockets = PrimaryHandler(handler);
        await Assert.That(sockets.MaxResponseDrainSize).IsEqualTo(0);
        await Assert.That(sockets.ResponseDrainTimeout).IsEqualTo(TimeSpan.Zero);
    }

    [Test, Timeout(10_000)]
    public async Task CancelledExchangeClosesTheUpstreamConnectionBeforeTheNextAdmission(CancellationToken ct)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using ServiceProvider provider = CreateProvider();
        using var client = new HttpClient(
            provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(CopilotHttpClientSetup.ClientName),
            disposeHandler: true);
        using var queue = new UpstreamAdmissionQueue(concurrency: 1);
        using var abort = new CancellationTokenSource();

        Task<(int First, int Second)> server = ServeAsync(listener, ct);
        AdmissionLease lease = await queue.AcquireAsync(new AdmissionRequest(), ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/v1/chat/completions");
        request.Version = HttpVersion.Version11;
        request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
        HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var exchange = new UpstreamExchange(response, lease, null, abort.Token);
        try
        {
            Stream body = await response.Content.ReadAsStreamAsync(exchange.Token);
            byte[] buffer = new byte[64];
            await Assert.That(await body.ReadAsync(buffer, exchange.Token)).IsGreaterThan(0);

            Task<AdmissionLease> next = queue.AcquireAsync(new AdmissionRequest(), ct).AsTask();
            await Assert.That(next.IsCompleted).IsFalse();

            // The deadline tears the response down and only then releases the slot.
            abort.Cancel();
            using AdmissionLease granted = await next.WaitAsync(ct);

            using HttpResponseMessage second = await client.GetAsync($"http://127.0.0.1:{port}/second", ct);
            await Assert.That((int)second.StatusCode).IsEqualTo(200);
            (int firstPort, int secondPort) = await server.WaitAsync(ct);
            // The aborted connection reached EOF and the next request opened a second connection
            // instead of reusing the one the product tore down.
            await Assert.That(secondPort).IsNotEqualTo(firstPort)
                .Because("the cancelled upstream connection must not be reused by the next admission");
        }
        finally
        {
            exchange.Dispose();
            listener.Stop();
            if (!server.IsCompleted)
            {
                try
                {
                    await server.WaitAsync(ct);
                }
                catch (Exception error) when (error is SocketException or ObjectDisposedException or OperationCanceledException)
                {
                    // The listener was stopped while the helper still waited for its peer.
                }
            }
        }
    }

    private static ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        CopilotHttpClientSetup.AddCopilotClient(services, primaryHandlerFactory: null);
        return services.BuildServiceProvider();
    }

    private static SocketsHttpHandler PrimaryHandler(HttpMessageHandler handler)
    {
        while (handler is DelegatingHandler { InnerHandler: { } inner })
        {
            handler = inner;
        }

        return handler as SocketsHttpHandler
            ?? throw new InvalidOperationException("the named client lost its primary handler");
    }

    private static async Task<(int First, int Second)> ServeAsync(TcpListener listener, CancellationToken ct)
    {
        using TcpClient first = await listener.AcceptTcpClientAsync(ct);
        int firstPort = ((IPEndPoint)first.Client.RemoteEndPoint!).Port;
        NetworkStream firstStream = first.GetStream();
        await ReadRequestAsync(firstStream, ct);
        await firstStream.WriteAsync(
            Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nTransfer-Encoding: chunked\r\n\r\n"),
            ct);
        byte[] frame = Encoding.ASCII.GetBytes("data: first\n\n");
        await firstStream.WriteAsync(
            Encoding.ASCII.GetBytes(frame.Length.ToString("x", CultureInfo.InvariantCulture) + "\r\n"), ct);
        await firstStream.WriteAsync(frame, ct);
        await firstStream.WriteAsync("\r\n"u8.ToArray(), ct);
        await firstStream.FlushAsync(ct);

        // The aborted connection must reach EOF; the second request may only be answered on a new
        // connection. Both halves are observed server-side, so no client-task scheduling decides.
        Task closed = ReadToEofAsync(firstStream, ct);
        using TcpClient second = await listener.AcceptTcpClientAsync(ct);
        int secondPort = ((IPEndPoint)second.Client.RemoteEndPoint!).Port;
        NetworkStream secondStream = second.GetStream();
        await ReadRequestAsync(secondStream, ct);
        await secondStream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n"), ct);
        await secondStream.FlushAsync(ct);

        await closed;
        return (firstPort, secondPort);
    }

    private static async Task ReadToEofAsync(NetworkStream stream, CancellationToken ct)
    {
        byte[] sink = new byte[256];
        try
        {
            while (await stream.ReadAsync(sink, ct) > 0)
            {
            }
        }
        catch (Exception error) when (error is IOException or SocketException)
        {
            // An aborted connection is the outcome this helper is waiting for.
        }
    }

    private static async Task ReadRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        byte[] buffer = new byte[1024];
        int read = 0;
        while (read < buffer.Length && (read < 4 || !EndsWithHeaderTerminator(buffer.AsSpan(0, read))))
        {
            int chunk = await stream.ReadAsync(buffer.AsMemory(read), ct);
            if (chunk == 0)
            {
                return;
            }

            read += chunk;
        }
    }

    private static bool EndsWithHeaderTerminator(ReadOnlySpan<byte> request) =>
        request.Length >= 4 && request[^4] == '\r' && request[^3] == '\n' && request[^2] == '\r' && request[^1] == '\n';
}
