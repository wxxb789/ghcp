using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Platform;
using Ghcp.Platform.Windows;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

public sealed class MsalRuntimeDownloadTests
{
    [Test, Timeout(10_000)]
    public async Task DefaultFeedCannotLeaveLoopback(CancellationToken ct)
    {
        var destinations = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var services = new ServiceCollection();
        CopilotHttpClientSetup.AddUpstreamClients(services, null, null, handler =>
        {
            OutboundGuard.Configure(handler);
            Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> guard =
                handler.ConnectCallback!;
            handler.ConnectCallback = (context, token) =>
            {
                destinations.Enqueue(context.DnsEndPoint.Host);
                return guard(context, token);
            };
        }, null);
        using ServiceProvider provider = services.BuildServiceProvider();
        using HttpClient client = provider.GetRequiredService<MsalRuntimeHttpClient>()();
        var fetch = new MsalRuntimeDownload(client, TimeProvider.System);
        using var body = new MemoryStream();
        var error = await Assert.That(async () => await fetch.FetchAsync(body, notice: null, ct))
            .Throws<MsalRuntimeDownloadException>();
        await Assert.That(error!.Message).IsEqualTo("could not read package: connection");
        await Assert.That(destinations).Contains("api.nuget.org");
        await Assert.That(destinations).Contains("www.nuget.org");
        await Assert.That(Chain(error!).Any(item =>
            item.Message.Contains(OutboundGuard.Marker + ": www.nuget.org:443", StringComparison.Ordinal))).IsTrue();
        await Assert.That(body.Length).IsEqualTo(0);
    }

    [Test]
    [Arguments(404)]
    [Arguments(500)]
    [Timeout(10_000)]
    public async Task NoticePrecedesPrimaryAndFallbackRequests(int status, CancellationToken ct)
    {
        byte[] package = [1, 2, 3];
        var requests = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await using WebApplication mock = CreateMock();
        mock.MapGet("/v3", () =>
        {
            requests.Enqueue("primary");
            return Results.StatusCode(status);
        });
        mock.MapGet("/v2", () =>
        {
            requests.Enqueue("fallback");
            return Results.Bytes(package);
        });
        await mock.StartAsync(ct);
        Uri origin = Origin(mock);
        using ServiceProvider provider = CreateServices();
        using HttpClient client = provider.GetRequiredService<MsalRuntimeHttpClient>()();
        var fetch = new MsalRuntimeDownload(client, TimeProvider.System, new Uri(origin, "/v3"),
            new Uri(origin, "/v2"), packageHash: Convert.ToHexStringLower(SHA256.HashData(package)));
        using var body = new MemoryStream();
        await fetch.FetchAsync(body, _ => requests.Enqueue("notice"), ct);
        await Assert.That(requests.SequenceEqual(["notice", "primary", "fallback"])).IsTrue();
        await Assert.That(body.ToArray().SequenceEqual(package)).IsTrue();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    [Timeout(10_000)]
    public async Task OversizeBodyIsRefusedWithOrWithoutContentLength(bool declared, CancellationToken ct)
    {
        byte[] package = [1, 2, 3, 4, 5];
        await using WebApplication mock = CreateMock();
        mock.MapGet("/", async (HttpContext context) =>
        {
            if (declared)
            {
                context.Response.ContentLength = package.Length;
            }

            await context.Response.Body.WriteAsync(package, context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
        });
        await mock.StartAsync(ct);
        using ServiceProvider provider = CreateServices();
        using HttpClient client = provider.GetRequiredService<MsalRuntimeHttpClient>()();
        var fetch = new MsalRuntimeDownload(client, TimeProvider.System, Origin(mock), limit: 4);
        using var body = new MemoryStream();
        var error = await Assert.That(async () => await fetch.FetchAsync(body, notice: null, ct))
            .Throws<MsalRuntimeDownloadException>();
        await Assert.That(error!.Message).IsEqualTo("could not read package: limit");
        await Assert.That(body.Length).IsEqualTo(declared ? 0L : 4L);
    }

    [Test, Timeout(10_000)]
    public async Task DeclaredLengthAtLimitStillRejectsStreamedOversizeMidCopy(CancellationToken ct)
    {
        byte[] package = [1, 2, 3, 4, 5];
        using var client = new HttpClient(new DeclaredLengthOversizeHandler(package, declaredLength: 4));
        var fetch = new MsalRuntimeDownload(
            client, TimeProvider.System, new Uri("http://127.0.0.1/package"), limit: 4);
        using var body = new MemoryStream();
        var error = await Assert.That(async () => await fetch.FetchAsync(body, notice: null, ct))
            .Throws<MsalRuntimeDownloadException>();
        await Assert.That(error!.Message).IsEqualTo("could not read package: limit");
        await Assert.That(body.Length).IsEqualTo(4L);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    [Timeout(10_000)]
    public async Task StalledBodyObservesDeadlineAndCallerCancellation(bool cancel, CancellationToken ct)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using WebApplication mock = CreateMock();
        mock.MapGet("/", async (HttpContext context) =>
        {
            await context.Response.Body.WriteAsync(new byte[] { 1 }, context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            started.SetResult();
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using CancellationTokenRegistration abort = context.RequestAborted.Register(() => stopped.TrySetResult());
            await stopped.Task;
        });
        await mock.StartAsync(ct);
        using ServiceProvider provider = CreateServices();
        using HttpClient client = provider.GetRequiredService<MsalRuntimeHttpClient>()();
        var clock = new ObservingFakeTimeProvider(DateTimeOffset.UnixEpoch);
        TimeSpan timeout = TimeSpan.FromSeconds(1);
        var fetch = new MsalRuntimeDownload(client, clock, Origin(mock), timeout: timeout);
        using var body = new MemoryStream();
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        long sequence = clock.TimerSequence;
        Task pending = fetch.FetchAsync(body, notice: null, cancelled.Token);
        await started.Task.WaitAsync(ct);
        await clock.WaitForTimerAsync(timeout, sequence).WaitAsync(ct);
        if (cancel)
        {
            await cancelled.CancelAsync();
            await Assert.That(async () => await pending).Throws<OperationCanceledException>();
        }
        else
        {
            clock.Advance(timeout - TimeSpan.FromTicks(1));
            await Assert.That(pending.IsCompleted).IsFalse();
            clock.Advance(TimeSpan.FromTicks(1));
            var error = await Assert.That(async () => await pending).Throws<MsalRuntimeDownloadException>();
            await Assert.That(error!.Message).IsEqualTo("could not read package: timeout");
        }
    }

    [Test, Timeout(10_000)]
    public async Task DeadlineAbortEndingTheStalledResponseIsClassifiedAsTimeout(CancellationToken ct)
    {
        var stalled = new ResponseEndedOnCancellationStream();
        using var client = new HttpClient(new StalledResponseHandler(stalled));
        var clock = new ObservingFakeTimeProvider(DateTimeOffset.UnixEpoch);
        TimeSpan timeout = TimeSpan.FromSeconds(1);
        var fetch = new MsalRuntimeDownload(client, clock, new Uri("http://127.0.0.1/package"), timeout: timeout);
        long sequence = clock.TimerSequence;
        Task pending = fetch.FetchAsync(Stream.Null, notice: null, ct);
        await stalled.ReadStarted.WaitAsync(ct);
        await clock.WaitForTimerAsync(timeout, sequence).WaitAsync(ct);
        clock.Advance(timeout);
        var error = await Assert.That(async () => await pending).Throws<MsalRuntimeDownloadException>();
        await Assert.That(error!.Message).IsEqualTo("could not read package: timeout");
        await Assert.That(Chain(error).OfType<HttpIOException>()
            .Any(item => item.HttpRequestError == HttpRequestError.ResponseEnded)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task CallerCancellationEndingTheStalledResponseIsReportedAsCancellation(CancellationToken ct)
    {
        var stalled = new ResponseEndedOnCancellationStream();
        using var client = new HttpClient(new StalledResponseHandler(stalled));
        var fetch = new MsalRuntimeDownload(
            client, new ObservingFakeTimeProvider(DateTimeOffset.UnixEpoch), new Uri("http://127.0.0.1/package"));
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task pending = fetch.FetchAsync(Stream.Null, notice: null, cancelled.Token);
        await stalled.ReadStarted.WaitAsync(ct);
        await cancelled.CancelAsync();
        await Assert.That(async () => await pending).Throws<OperationCanceledException>();
    }

    [Test, Timeout(10_000)]
    public async Task ClassifierMapsEveryFailureKindToStableCause(CancellationToken ct)
    {
        (Exception Exception, string Kind)[] cases =
        [
            (new HttpIOException(HttpRequestError.ResponseEnded, "raw localized"), "length-mismatch"),
            (new HttpRequestException("raw", new HttpIOException(HttpRequestError.ResponseEnded, "raw")), "length-mismatch"),
            (new IOException("raw", new System.Net.Sockets.SocketException(
                (int)System.Net.Sockets.SocketError.ConnectionReset)), "connection-reset"),
            (new HttpRequestException("raw", new IOException("raw", new System.Net.Sockets.SocketException(
                (int)System.Net.Sockets.SocketError.ConnectionAborted))), "connection-reset"),
            (new TimeoutException("raw"), "timeout"),
            (new OperationCanceledException("raw"), "timeout"),
            (new HttpRequestException("raw", null, HttpStatusCode.ServiceUnavailable), "http-status"),
            (new HttpRequestException("raw", new AuthenticationException("raw")), "tls"),
            (new HttpRequestException("raw", new System.Net.Sockets.SocketException(
                (int)System.Net.Sockets.SocketError.ConnectionRefused)), "connection"),
        ];
        foreach ((Exception exception, string kind) in cases)
        {
            ct.ThrowIfCancellationRequested();
            await Assert.That(MsalRuntimeDownload.Classify(exception)).IsEqualTo(kind);
            await Assert.That(MsalRuntimeDownload.Describe(exception)).IsEqualTo("could not read package: " + kind);
        }
    }

    [Test, Timeout(10_000)]
    public async Task PrimaryConnectionFailureFallsBackToV2AndSucceeds(CancellationToken ct)
    {
        byte[] package = [1, 2, 3, 5, 8, 13];
        var requests = new List<string>();
        using var client = new HttpClient(new PrimaryFailureHandler(package, requests));
        var fetch = new MsalRuntimeDownload(
            client,
            TimeProvider.System,
            new Uri("https://primary.example/v3/package"),
            new Uri("https://fallback.example/v2/package"),
            packageHash: Convert.ToHexStringLower(SHA256.HashData(package)));
        using var body = new MemoryStream();
        await fetch.FetchAsync(body, notice: null, ct);

        await Assert.That(requests.SequenceEqual(["primary.example", "fallback.example"])).IsTrue();
        await Assert.That(body.ToArray().SequenceEqual(package)).IsTrue();
    }

    private static IEnumerable<Exception> Chain(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            yield return current;
        }
    }

    private static ServiceProvider CreateServices()
    {
        var services = new ServiceCollection();
        CopilotHttpClientSetup.AddUpstreamClients(services, null, null, OutboundGuard.Configure, null);
        return services.BuildServiceProvider();
    }

    private static WebApplication CreateMock()
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        return builder.Build();
    }

    private static Uri Origin(WebApplication mock) =>
        new(mock.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());

    private sealed class StalledResponseHandler(Stream body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });
    }

    private sealed class DeclaredLengthOversizeHandler(byte[] body, long declaredLength) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = new StreamContent(new MemoryStream(body));
            content.Headers.ContentLength = declaredLength;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class PrimaryFailureHandler(byte[] package, List<string> requests) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string host = request.RequestUri!.Host;
            lock (requests)
            {
                requests.Add(host);
            }

            if (host == "primary.example")
            {
                return Task.FromException<HttpResponseMessage>(
                    new HttpRequestException("TLS handshake failed", new AuthenticationException("TLS handshake failed")));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(package),
            });
        }
    }

    private sealed class ResponseEndedOnCancellationStream : Stream
    {
        private readonly TaskCompletionSource readStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task ReadStarted => readStarted.Task;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            readStarted.TrySetResult();
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellationToken.Register(() => stopped.TrySetResult()))
            {
                await stopped.Task.ConfigureAwait(false);
            }

            throw new HttpIOException(HttpRequestError.ResponseEnded, "stalled response ended on abort");
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
