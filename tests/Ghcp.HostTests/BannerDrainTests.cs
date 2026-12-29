using System.Net;
using System.Net.Sockets;
using System.Text;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.StartCommand;
using Ghcp.Hosting;
using Ghcp.Kernel.GhcpVersion;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

public sealed class BannerDrainTests
{
    [Test, Timeout(10_000)]
    public async Task BannerAppearsOnlyAfterThePortAcceptsAndNamesTheEndpointAndFallbacks(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        var occupied = new TcpListener(IPAddress.Loopback, 0);
        occupied.Start();
        int occupiedPort = ((IPEndPoint)occupied.LocalEndpoint).Port;
        var probe = new BannerProbeWriter();
        using var error = new StringWriter();
        string home = HostFixture.NewTempDirectory("ghcp-banner");

        try
        {
            var environment = new TestHostEnvironment(
                home,
                new() { ["GHCP_HOME"] = home, ["GHCP_EDITOR_VERSION_URL"] = "off" });
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // The configured port is taken: only the seam binding 127.0.0.1:0 can start, which is what
            // closes the probe-release-bind race.
            Task<int> run = StartCommand.RunAsync(
                new StartCommandOptions("127.0.0.1", occupiedPort.ToString(), MockCredentials.GitHubToken, mock.Url)
                {
                    GitHubBaseUrl = mock.Url,
                    ConfigureSocketsHandler = OutboundGuard.Configure,
                    BindEphemeralPort = probe.Bind,
                },
                environment,
                TimeProvider.System,
                probe,
                error,
                cancellation.Token);

            await WaitForBannerAsync(probe, run, error, ct);
            await Assert.That(probe.Port.HasValue).IsTrue();
            cancellation.Cancel();

            int exitCode = await run.WaitAsync(ct);
            string expectedBanner = StartupBanner.Render(
                new StartupBannerInput(
                    GhcpVersion.Informational,
                    "default",
                    mock.Url,
                    $"http://127.0.0.1:{probe.Port}/dashboard",
                    $"http://127.0.0.1:{probe.Port}",
                    new ModelFallbackValues("claude-opus-5.5", "claude-sonnet-5", "claude-haiku-4.5")),
                color: false) + "\n" + "Shutting down gracefully..." + Environment.NewLine;

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(probe.ConnectFailure).IsNull();
            await Assert.That(probe.Text).IsEqualTo(expectedBanner);
            await Assert.That(error.ToString()).IsEqualTo(
                "ghcp: warning: Dashboard named-account migration is unavailable while a process-wide GitHub token or GHE tenant override is active."
                + Environment.NewLine);
        }
        finally
        {
            occupied.Stop();
            Directory.Delete(home, recursive: true);
        }
    }

    [Test, Timeout(10_000)]
    public async Task BannerNamesTheStoreLoginAndStripsTheEndpointTrailingSlash(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync(apiBaseOverrideSuffix: "/");
        var probe = new BannerProbeWriter();
        using var error = new StringWriter();
        string home = HostFixture.NewTempDirectory("ghcp-banner");

        try
        {
            await HostStoreFixture.WriteStoredCredentialAsync(home, MockCredentials.GitHubToken);
            var environment = new TestHostEnvironment(
                home,
                new() { ["GHCP_HOME"] = home, ["GHCP_EDITOR_VERSION_URL"] = "off" });
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task<int> run = StartCommand.RunAsync(
                new StartCommandOptions("127.0.0.1", null, null, mock.Url, mock.Url)
                {
                    ConfigureSocketsHandler = OutboundGuard.Configure,
                    BindEphemeralPort = probe.Bind,
                },
                environment,
                TimeProvider.System,
                probe,
                error,
                cancellation.Token);

            await WaitForBannerAsync(probe, run, error, ct);
            await Assert.That(probe.Port.HasValue).IsTrue();
            cancellation.Cancel();

            int exitCode = await run.WaitAsync(ct);
            string expectedBanner = StartupBanner.Render(
                new StartupBannerInput(
                    GhcpVersion.Informational,
                    "mock-user",
                    mock.Url,
                    $"http://127.0.0.1:{probe.Port}/dashboard",
                    $"http://localhost:{probe.Port}",
                    new ModelFallbackValues("claude-opus-5.5", "claude-sonnet-5", "claude-haiku-4.5")),
                color: false) + "\n" + "Shutting down gracefully..." + Environment.NewLine;

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(probe.ConnectFailure).IsNull();
            await Assert.That(probe.Text).IsEqualTo(expectedBanner);
            await Assert.That(error.ToString()).IsEmpty();
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Test, Timeout(10_000)]
    public async Task BannerUsesFallbackValuesFromEnvironmentAndFile(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        var probe = new BannerProbeWriter();
        using var error = new StringWriter();
        string home = HostFixture.NewTempDirectory("ghcp-banner");

        try
        {
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(
                home,
                """{"modelFallback":{"claudeSonnet":"file-sonnet","claudeHaiku":"file-haiku"}}""");
            var environment = new TestHostEnvironment(
                home,
                new()
                {
                    ["GHCP_HOME"] = home,
                    ["GHCP_EDITOR_VERSION_URL"] = "off",
                    ["MODEL_FALLBACK_CLAUDE_OPUS"] = "env-opus",
                });
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Task<int> run = StartCommand.RunAsync(
                new StartCommandOptions("127.0.0.1", null, MockCredentials.GitHubToken, mock.Url)
                {
                    GitHubBaseUrl = mock.Url,
                    ConfigureSocketsHandler = OutboundGuard.Configure,
                    BindEphemeralPort = probe.Bind,
                },
                environment,
                TimeProvider.System,
                probe,
                error,
                cancellation.Token);

            await WaitForBannerAsync(probe, run, error, ct);
            await Assert.That(probe.Port.HasValue).IsTrue();
            cancellation.Cancel();

            int exitCode = await run.WaitAsync(ct);
            string expectedBanner = StartupBanner.Render(
                new StartupBannerInput(
                    GhcpVersion.Informational,
                    "default",
                    mock.Url,
                    $"http://127.0.0.1:{probe.Port}/dashboard",
                    $"http://127.0.0.1:{probe.Port}",
                    new ModelFallbackValues("env-opus", "file-sonnet", "file-haiku")),
                color: false) + "\n" + "Shutting down gracefully..." + Environment.NewLine;

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(probe.Text).IsEqualTo(expectedBanner);
            await Assert.That(error.ToString()).IsEqualTo(
                "ghcp: warning: Dashboard named-account migration is unavailable while a process-wide GitHub token or GHE tenant override is active."
                + Environment.NewLine);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Test, Timeout(10_000)]
    public async Task OccupiedPortExitsOneWithNoBanner(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var probe = new BannerProbeWriter();
        using var error = new StringWriter();
        string home = HostFixture.NewTempDirectory("ghcp-banner");

        try
        {
            var environment = new TestHostEnvironment(
                home,
                new() { ["GHCP_HOME"] = home, ["GHCP_EDITOR_VERSION_URL"] = "off" });
            int exitCode = await StartCommand.RunAsync(
                new StartCommandOptions("127.0.0.1", port.ToString(), MockCredentials.GitHubToken, mock.Url)
                {
                    GitHubBaseUrl = mock.Url,
                    ConfigureSocketsHandler = OutboundGuard.Configure,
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

    [Test, Timeout(10_000)]
    public async Task CatalogStartupFailureExitsOne(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        mock.Control.SetModelsStatus(500);
        var probe = new BannerProbeWriter();
        using var error = new StringWriter();
        string home = HostFixture.NewTempDirectory("ghcp-banner");

        try
        {
            var environment = new TestHostEnvironment(
                home,
                new() { ["GHCP_HOME"] = home, ["GHCP_EDITOR_VERSION_URL"] = "off" });
            int exitCode = await StartCommand.RunAsync(
                new StartCommandOptions("127.0.0.1", null, MockCredentials.GitHubToken, mock.Url)
                {
                    GitHubBaseUrl = mock.Url,
                    ConfigureSocketsHandler = OutboundGuard.Configure,
                    BindEphemeralPort = probe.Bind,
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

    [Test, Timeout(10_000)]
    public async Task DrainLetsAHeldStreamFinishWithDone(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync(holdStream: true);
        using var output = new SignalTextWriter("Shutting down gracefully...");
        using var error = new StringWriter();
        await using DrainProbeProduct product = await DrainProbeProduct.StartAsync(
            mock.Url,
            output,
            error,
            shutdownTimeout: TimeSpan.FromSeconds(10), ct);
        HttpClient client = DrainProbeProduct.NewClient();

        using HttpResponseMessage response = await SendStreamingAsync(product.Url, client, ct);
        await Assert.That(mock.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(1);
        Task<string> bodyTask = response.Content.ReadAsStringAsync(ct);

        product.App.Lifetime.StopApplication();
        Task stopTask = product.App.WaitForShutdownAsync(ct);
        await output.Ready.WaitAsync(ct);
        await Assert.That(bodyTask.IsCompleted).IsFalse();
        await Assert.That(await RefusesNewConnectionsAsync(product.Port, ct)).IsTrue();

        mock.Gate.Release();

        string body = await bodyTask.WaitAsync(ct);
        await stopTask.WaitAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(body.EndsWith("data: [DONE]\n\n", StringComparison.Ordinal)).IsTrue();
        await Assert.That(output.Text).Contains("Shutting down gracefully...");
        await Assert.That(error.ToString()).IsEmpty();
    }

    [Test, Timeout(10_000)]
    public async Task DrainCapWarnsAndStillStops(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync(holdStream: true);
        using var output = new SignalTextWriter("Shutting down gracefully...");
        using var error = new StringWriter();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        await using DrainProbeProduct product = await DrainProbeProduct.StartAsync(
            mock.Url, output, error, shutdownTimeout: TimeSpan.FromMilliseconds(500), ct, clock);
        HttpClient client = DrainProbeProduct.NewClient();

        using HttpResponseMessage response = await SendStreamingAsync(product.Url, client, ct);
        await Assert.That(mock.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(1);

        product.App.Lifetime.StopApplication();
        Task stopTask = product.App.WaitForShutdownAsync(ct);
        clock.Advance(TimeSpan.FromMilliseconds(600));
        await output.Ready.WaitAsync(ct);
        await stopTask.WaitAsync(ct);

        await Assert.That(output.Text).Contains("Shutting down gracefully...");
        await Assert.That(error.ToString()).Contains("shutdown timed out");
    }

    [Test, Timeout(10_000)]
    public async Task AClientDisconnectDuringDrainDoesNotWarn(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        using var error = new StringWriter();
        using var tracker = new ShutdownDrainTracker(TimeSpan.FromSeconds(10), clock, error);
        tracker.MarkStopping();

        using var earlyAbort = new CancellationTokenSource();
        using (tracker.TrackRequest(ContextFor(earlyAbort.Token)))
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            earlyAbort.Cancel();
        }

        await Assert.That(error.ToString()).IsEmpty();

        using var cappedAbort = new CancellationTokenSource();
        using (tracker.TrackRequest(ContextFor(cappedAbort.Token)))
        {
            clock.Advance(TimeSpan.FromSeconds(10));
            cappedAbort.Cancel();
        }

        await Assert.That(error.ToString()).Contains("shutdown timed out after 10 s");
    }

    private static DefaultHttpContext ContextFor(CancellationToken requestAborted)
    {
        var context = new DefaultHttpContext();
        context.Features.Set<IHttpRequestLifetimeFeature>(new RequestLifetime(requestAborted));
        return context;
    }

    private static async Task WaitForBannerAsync(
        BannerProbeWriter probe,
        Task<int> run,
        TextWriter error,
        CancellationToken ct)
    {
        Task first = await Task.WhenAny(probe.Ready, run).WaitAsync(ct);
        if (ReferenceEquals(first, run))
        {
            throw new InvalidOperationException(
                "start exited before the banner: " + await run + " stderr: " + error);
        }
    }

    private static async Task<bool> RefusesNewConnectionsAsync(int port, CancellationToken ct)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5), TimeProvider.System);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);

        while (!cancellation.IsCancellationRequested)
        {
            using var client = new TcpClient();
            try
            {
                await client.ConnectAsync(IPAddress.Loopback, port, cancellation.Token);
            }
            catch (SocketException)
            {
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }

            await Task.Yield();
        }

        return false;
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

    private sealed class BannerProbeWriter : TextWriter
    {
        private readonly StringBuilder _text = new();
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private string? _listenUrl;
        private bool _probed;
        private bool _readySeen;

        public override Encoding Encoding => Encoding.UTF8;

        public Task Ready => _ready.Task;

        /// <summary>The port Kestrel actually bound, reported by the seam before the banner is written.</summary>
        public int? Port => _listenUrl is null ? null : new Uri(_listenUrl).Port;

        public void Bind(string listenUrl) => _listenUrl = listenUrl;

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

            MarkReadyIfComplete();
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

            MarkReadyIfComplete();

            if (_probed || !value.Contains("ghcp v", StringComparison.Ordinal))
            {
                return;
            }

            _probed = true;
            try
            {
                using var client = new TcpClient();
                client.Connect(
                    IPAddress.Loopback,
                    Port ?? throw new InvalidOperationException("the product reported no bound port"));
            }
            catch (Exception ex)
            {
                ConnectFailure = ex;
            }
        }

        private void MarkReadyIfComplete()
        {
            if (_readySeen)
            {
                return;
            }

            bool complete;
            lock (_text)
            {
                complete = _text.ToString().Contains("    claude-haiku-*", StringComparison.Ordinal);
            }

            if (complete)
            {
                _readySeen = true;
                _ready.TrySetResult();
            }
        }
    }

    private sealed class RequestLifetime : IHttpRequestLifetimeFeature
    {
        public RequestLifetime(CancellationToken requestAborted)
        {
            RequestAborted = requestAborted;
        }

        public CancellationToken RequestAborted { get; set; }

        public void Abort()
        {
        }
    }

    private sealed class SignalTextWriter : TextWriter
    {
        private readonly string _marker;
        private readonly StringBuilder _text = new();
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _signaled;

        public SignalTextWriter(string marker)
        {
            _marker = marker;
        }

        public override Encoding Encoding => Encoding.UTF8;

        public Task Ready => _ready.Task;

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

        public override void Write(char value)
        {
            lock (_text)
            {
                _text.Append(value);
                SignalIfMatched();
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
                SignalIfMatched();
            }
        }

        public override void Write(ReadOnlySpan<char> buffer)
        {
            lock (_text)
            {
                _text.Append(buffer);
                SignalIfMatched();
            }
        }

        public override void WriteLine(string? value)
        {
            Write(value);
            Write(new string(NewLine));
        }

        private void SignalIfMatched()
        {
            if (!_signaled && _text.ToString().Contains(_marker, StringComparison.Ordinal))
            {
                _signaled = true;
                _ready.TrySetResult();
            }
        }
    }

    private sealed class DrainProbeProduct : IAsyncDisposable
    {
        private DrainProbeProduct(WebApplication app, string url, int port)
        {
            App = app;
            Url = url;
            Port = port;
        }

        public WebApplication App { get; }

        public string Url { get; }

        public int Port { get; }

        public static async Task<DrainProbeProduct> StartAsync(
            string mockUrl,
            TextWriter output,
            TextWriter error,
            TimeSpan shutdownTimeout,
            CancellationToken ct,
            TimeProvider? clock = null)
        {
            var options = new GhcpRuntimeOptions
            {
                Host = "127.0.0.1",
                Port = 0,
                GitHubToken = MockCredentials.GitHubToken,
                GitHubApiBaseUrl = new Uri(mockUrl + "/"),
                ShutdownTimeout = shutdownTimeout,
                TimeProvider = clock ?? TimeProvider.System,
                ConsoleOut = output,
                ConsoleError = error,
                ConfigureSocketsHandler = OutboundGuard.Configure,
            };

            WebApplication app = await Ghcp.Hosting.GhcpApplication.CreateAsync(
                options,
                builder => builder.WebHost.UseUrls("http://127.0.0.1:0"),
                ct);
            await app.StartAsync(ct);
            string url = app.Services
                .GetRequiredService<IServer>()
                .Features
                .Get<IServerAddressesFeature>()!
                .Addresses
                .Single();
            return new DrainProbeProduct(app, url, new Uri(url).Port);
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
