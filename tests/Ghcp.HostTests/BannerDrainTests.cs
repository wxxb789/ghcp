using System.Net;
using System.Net.Sockets;
using System.Text;
using Ghcp.Features.StartCommand;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

public sealed class BannerDrainTests
{
    [Test, Timeout(30_000)]
    public async Task BannerAppearsOnlyAfterThePortAcceptsAndNamesTheEndpointAndFallbacks(CancellationToken ct)
    {
        await using RealMockServer mock = await RealMockServer.StartAsync(holdStream: false);
        int port = FindFreePort();
        var probe = new BannerProbeWriter(port);
        using var error = new StringWriter();
        string home = NewTempDirectory();

        try
        {
            var environment = new TestHostEnvironment(
                home,
                new() { ["GHCP_HOME"] = home, ["GHCP_EDITOR_VERSION_URL"] = "off" });
            using var cancellation = new CancellationTokenSource();
            Task<int> run = StartCommand.RunAsync(
                new StartCommandOptions("127.0.0.1", port.ToString(), MockCredentials.GitHubToken, mock.Url)
                {
                    GitHubBaseUrl = mock.Url,
                },
                environment,
                TimeProvider.System,
                probe,
                error,
                cancellation.Token);

            await WaitUntilAsync(
                () => probe.Text.Contains("Local Proxy", StringComparison.Ordinal) || run.IsCompleted,
                ct);

            if (run.IsCompleted)
            {
                throw new InvalidOperationException(
                    "start exited before the banner: " + await run + " stderr: " + error);
            }

            cancellation.Cancel();

            int exitCode = await run.WaitAsync(TimeSpan.FromSeconds(20), ct);
            string banner = probe.Text;

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(probe.ConnectFailure).IsNull();
            await Assert.That(banner).Contains("ghcp v");
            await Assert.That(banner).Contains("Account     default");
            await Assert.That(banner).Contains("Endpoint    " + mock.Url);
            await Assert.That(banner).Contains("Local Proxy http://127.0.0.1:" + port);
            await Assert.That(banner).Contains("Fallbacks");
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Test, Timeout(30_000)]
    public async Task OccupiedPortExitsOneWithNoBanner(CancellationToken ct)
    {
        await using RealMockServer mock = await RealMockServer.StartAsync(holdStream: false);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var probe = new BannerProbeWriter(port);
        using var error = new StringWriter();
        string home = NewTempDirectory();

        try
        {
            var environment = new TestHostEnvironment(
                home,
                new() { ["GHCP_HOME"] = home, ["GHCP_EDITOR_VERSION_URL"] = "off" });
            int exitCode = await StartCommand.RunAsync(
                new StartCommandOptions("127.0.0.1", port.ToString(), MockCredentials.GitHubToken, mock.Url)
                {
                    GitHubBaseUrl = mock.Url,
                },
                environment,
                TimeProvider.System,
                probe,
                error,
                ct);

            await Assert.That(exitCode).IsEqualTo(1);
            await Assert.That(probe.Text).IsEmpty();
        }
        finally
        {
            listener.Stop();
            Directory.Delete(home, recursive: true);
        }
    }

    [Test, Timeout(30_000)]
    public async Task CatalogStartupFailureExitsOne(CancellationToken ct)
    {
        await using RealMockServer mock = await RealMockServer.StartAsync(holdStream: false);
        mock.Control.SetModelsStatus(500);
        var probe = new BannerProbeWriter(FindFreePort());
        using var error = new StringWriter();
        string home = NewTempDirectory();

        try
        {
            var environment = new TestHostEnvironment(
                home,
                new() { ["GHCP_HOME"] = home, ["GHCP_EDITOR_VERSION_URL"] = "off" });
            int exitCode = await StartCommand.RunAsync(
                new StartCommandOptions("127.0.0.1", FindFreePort().ToString(), MockCredentials.GitHubToken, mock.Url)
                {
                    GitHubBaseUrl = mock.Url,
                },
                environment,
                TimeProvider.System,
                probe,
                error,
                ct);

            await Assert.That(exitCode).IsEqualTo(1);
            await Assert.That(error.ToString()).Contains("Failed to get models");
            await Assert.That(probe.Text).DoesNotContain("Fallbacks");
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Test, Timeout(30_000)]
    public async Task DrainLetsAHeldStreamFinishWithDone(CancellationToken ct)
    {
        await using RealMockServer mock = await RealMockServer.StartAsync(holdStream: true);
        using var output = new StringWriter();
        using var error = new StringWriter();
        await using DrainProbeProduct product = await DrainProbeProduct.StartAsync(mock.Url, output, error, shutdownTimeout: TimeSpan.FromSeconds(10));
        HttpClient client = DrainProbeProduct.NewClient();

        using HttpResponseMessage response = await SendStreamingAsync(product.Url, client, ct);
        await WaitUntilAsync(() => mock.Control.GetPathCount(MockEndpointMap.ChatPath) == 1, ct);

        product.App.Lifetime.StopApplication();
        mock.Gate.Release();

        string body = await response.Content.ReadAsStringAsync(ct);
        await product.App.WaitForShutdownAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(body.EndsWith("data: [DONE]\n\n", StringComparison.Ordinal)).IsTrue();
        await Assert.That(output.ToString()).Contains("Shutting down gracefully...");
        await Assert.That(error.ToString()).IsEmpty();
    }

    [Test, Timeout(30_000)]
    public async Task DrainCapWarnsAndStillStops(CancellationToken ct)
    {
        await using RealMockServer mock = await RealMockServer.StartAsync(holdStream: true);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        await using DrainProbeProduct product = await DrainProbeProduct.StartAsync(
            mock.Url, output, error, shutdownTimeout: TimeSpan.FromMilliseconds(500), clock: clock);
        HttpClient client = DrainProbeProduct.NewClient();

        using HttpResponseMessage response = await SendStreamingAsync(product.Url, client, ct);
        await WaitUntilAsync(() => mock.Control.GetPathCount(MockEndpointMap.ChatPath) == 1, ct);

        product.App.Lifetime.StopApplication();
        clock.Advance(TimeSpan.FromMilliseconds(600));

        await product.App.WaitForShutdownAsync(ct).WaitAsync(TimeSpan.FromSeconds(15), ct);

        await Assert.That(output.ToString()).Contains("Shutting down gracefully...");
        await Assert.That(error.ToString()).Contains("shutdown timed out");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));

        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private static async Task<HttpResponseMessage> SendStreamingAsync(
        string productUrl,
        HttpClient client,
        CancellationToken ct)
    {
        byte[] body = await File.ReadAllBytesAsync(
            Path.Combine(HostFixture.ScenariosDirectory(), "s2", "request.json"), ct);
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        var request = new HttpRequestMessage(HttpMethod.Post, productUrl + "/chat/completions")
        {
            Content = content,
        };
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static int FindFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string NewTempDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"ghcp-banner-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class BannerProbeWriter : TextWriter
    {
        private readonly int _port;
        private readonly StringBuilder _text = new();
        private bool _probed;

        public BannerProbeWriter(int port)
        {
            _port = port;
        }

        public override Encoding Encoding => Encoding.UTF8;

        public string Text
        {
            get
            {
                lock (_text)
                {
                    return _text.ToString();
                }
            }
        }

        public Exception? ConnectFailure { get; private set; }

        public override void Write(char value)
        {
            lock (_text)
            {
                _text.Append(value);
            }
        }

        public override void Write(string? value)
        {
            if (value is null)
            {
                return;
            }

            lock (_text)
            {
                _text.Append(value);
            }

            if (_probed || !value.Contains("ghcp v", StringComparison.Ordinal))
            {
                return;
            }

            _probed = true;
            try
            {
                using var client = new TcpClient();
                client.Connect(IPAddress.Loopback, _port);
            }
            catch (Exception ex)
            {
                ConnectFailure = ex;
            }
        }
    }

    private sealed class RealMockServer : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private RealMockServer(WebApplication app, string url, MockControlState control, MockStreamGate gate)
        {
            _app = app;
            Url = url;
            Control = control;
            Gate = gate;
        }

        public string Url { get; }

        public MockControlState Control { get; }

        public MockStreamGate Gate { get; }

        public static async Task<RealMockServer> StartAsync(bool holdStream)
        {
            int port = FindFreePort();
            var options = new MockUpstreamOptions
            {
                Port = port,
                ScenariosDirectory = HostFixture.ScenariosDirectory(),
                HoldStreamUntilReleased = holdStream,
            };

            WebApplication app = MockUpstreamApplication.Create(
                options,
                builder => builder.WebHost.UseUrls($"http://127.0.0.1:{port}"));
            await app.StartAsync();
            return new RealMockServer(
                app,
                $"http://127.0.0.1:{port}",
                app.Services.GetRequiredService<MockControlState>(),
                app.Services.GetRequiredService<MockStreamGate>());
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private sealed class DrainProbeProduct : IAsyncDisposable
    {
        private DrainProbeProduct(WebApplication app, string url)
        {
            App = app;
            Url = url;
        }

        public WebApplication App { get; }

        public string Url { get; }

        public static async Task<DrainProbeProduct> StartAsync(
            string mockUrl,
            TextWriter output,
            TextWriter error,
            TimeSpan shutdownTimeout,
            TimeProvider? clock = null)
        {
            int port = FindFreePort();
            var options = new Ghcp.Features.GhcpConfiguration.GhcpRuntimeOptions
            {
                Host = "127.0.0.1",
                Port = port,
                GitHubToken = MockCredentials.GitHubToken,
                GitHubApiBaseUrl = new Uri(mockUrl + "/"),
                ShutdownTimeout = shutdownTimeout,
                TimeProvider = clock ?? TimeProvider.System,
                ConsoleOut = output,
                ConsoleError = error,
            };

            WebApplication app = await Ghcp.Hosting.GhcpApplication.CreateAsync(
                options,
                builder => builder.WebHost.UseUrls($"http://127.0.0.1:{port}"),
                CancellationToken.None);
            await app.StartAsync();
            return new DrainProbeProduct(app, $"http://127.0.0.1:{port}");
        }

        public static HttpClient NewClient() =>
            new(new SocketsHttpHandler { UseProxy = false }, disposeHandler: true)
            {
                Timeout = TimeSpan.FromSeconds(30),
            };

        public async ValueTask DisposeAsync()
        {
            await App.StopAsync();
            await App.DisposeAsync();
        }
    }
}
