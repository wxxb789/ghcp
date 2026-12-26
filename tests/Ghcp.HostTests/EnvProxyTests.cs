using System.Net;
using System.Text;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.StartCommand;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using EnvProxy = Ghcp.Features.UpstreamProxyFromEnv.UpstreamProxyFromEnv;

namespace Ghcp.HostTests;

public sealed class EnvProxyTests
{
    [Test, Timeout(10_000)]
    public async Task ProxyFromEnvironmentRoutesTheExchangeCatalogAndChatThroughTheStub(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        using ProxyLogDirectory log = ProxyLogDirectory.Create("ghcp-proxy");
        await using MockConnectProxy proxy = MockConnectProxy.Start(0, log.Path);

        try
        {
            TestHostEnvironment environment = ProxyEnvironment(("HTTP_PROXY", $"http://127.0.0.1:{proxy.Port}"));

            await using RealProduct product = await RealProduct.StartAsync(mock.Url, EnvProxy.Create(environment), ct);
            await product.SendChatAsync(ct);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                ex.Message + " | entries: " + string.Join(",", proxy.Entries.Select(e => e.Method + " " + e.Authority)),
                ex);
        }

        await Assert.That(proxy.Entries.Any(e => e.Authority == mock.Authority)).IsTrue();
        await Assert.That(proxy.Entries.Count).IsGreaterThanOrEqualTo(2);
        await Assert.That(mock.Control.GetPathCount(MockEndpointMap.TokenPath)).IsEqualTo(1);
        await Assert.That(mock.Control.GetPathCount(MockEndpointMap.ModelsPath)).IsEqualTo(1);
        await Assert.That(mock.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task NoProxyMatchLeavesTheStubLogEmpty(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        using ProxyLogDirectory log = ProxyLogDirectory.Create("ghcp-proxy");
        await using MockConnectProxy proxy = MockConnectProxy.Start(0, log.Path);

        TestHostEnvironment environment = ProxyEnvironment(
            ("HTTP_PROXY", $"http://127.0.0.1:{proxy.Port}"),
            ("NO_PROXY", mock.Authority));

        await using RealProduct product = await RealProduct.StartAsync(mock.Url, EnvProxy.Create(environment), ct);
        await product.SendChatAsync(ct);

        await Assert.That(proxy.Entries.Count).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task ProxyEnvFlagRoutesTheExchangeCatalogAndChatThroughTheStub(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        using ProxyLogDirectory log = ProxyLogDirectory.Create("ghcp-proxy");
        await using MockConnectProxy proxy = MockConnectProxy.Start(0, log.Path);

        string home = HostFixture.NewTempDirectory("ghcp-envproxy");
        try
        {
            TestHostEnvironment environment = StartProxyEnvironment(
                home, ("HTTP_PROXY", $"http://127.0.0.1:{proxy.Port}"));
            (int exitCode, string error) = await StartWithBannerAndChatAsync(
                mock, environment, proxyEnvFlag: true, ct);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(error).IsEqualTo(
                "ghcp: warning: Dashboard named-account migration is unavailable while a process-wide GitHub token or GHE tenant override is active."
                + Environment.NewLine);
            await Assert.That(proxy.Entries.Any(e => e.Authority == mock.Authority)).IsTrue();
            await Assert.That(proxy.Entries.Count).IsGreaterThanOrEqualTo(2);
            await Assert.That(mock.Control.GetPathCount(MockEndpointMap.TokenPath)).IsEqualTo(1);
            await Assert.That(mock.Control.GetPathCount(MockEndpointMap.ModelsPath)).IsEqualTo(1);
            await Assert.That(mock.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(1);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Test, Timeout(10_000)]
    public async Task OffModeNeverReadsTheProxyVariables(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        using ProxyLogDirectory log = ProxyLogDirectory.Create("ghcp-proxy");
        await using MockConnectProxy proxy = MockConnectProxy.Start(0, log.Path);

        string home = HostFixture.NewTempDirectory("ghcp-envproxy");
        try
        {
            TestHostEnvironment environment = StartProxyEnvironment(
                home, ("HTTP_PROXY", $"http://127.0.0.1:{proxy.Port}"));
            (int exitCode, string error) = await StartWithBannerAndChatAsync(
                mock, environment, proxyEnvFlag: false, ct);

            await Assert.That(exitCode).IsEqualTo(0);
            await Assert.That(error).IsEqualTo(
                "ghcp: warning: Dashboard named-account migration is unavailable while a process-wide GitHub token or GHE tenant override is active."
                + Environment.NewLine);
            await Assert.That(proxy.Entries.Count).IsEqualTo(0);
            await Assert.That(mock.Control.GetPathCount(MockEndpointMap.TokenPath)).IsEqualTo(1);
            await Assert.That(mock.Control.GetPathCount(MockEndpointMap.ModelsPath)).IsEqualTo(1);
            await Assert.That(mock.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(1);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Test, Timeout(10_000)]
    public async Task UserInfoReachesTheStubAsBasicProxyAuthorization(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        using ProxyLogDirectory log = ProxyLogDirectory.Create("ghcp-proxy");
        await using MockConnectProxy proxy = MockConnectProxy.Start(
            0,
            log.Path,
            requiredAuthorization: "Basic dTpw");

        TestHostEnvironment environment = ProxyEnvironment(
            ("HTTP_PROXY", $"http://u:p@127.0.0.1:{proxy.Port}"));

        await using RealProduct product = await RealProduct.StartAsync(mock.Url, EnvProxy.Create(environment), ct);
        await product.SendChatAsync(ct);

        await Assert.That(proxy.Entries.Any(e => e.ProxyAuthorization == "Basic dTpw")).IsTrue();
    }

    [Test, Timeout(10_000)]
    [Arguments("socks5h://u:p@127.0.0.1:1")]
    [Arguments("socks4://u:p@h:1")]
    [Arguments("http://u:p@[::bad")]
    [Arguments("::bad")]
    public async Task BadProxyVariablesExitOneNamingTheVariableWithoutUserInfo(string value, CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-envproxy");
        try
        {
            var host = new TestHostEnvironment(
                home,
                new()
                {
                    ["GHCP_HOME"] = home,
                    ["GHCP_USE_ENV_PROXY"] = "1",
                    ["HTTP_PROXY"] = value,
                    ["GHCP_EDITOR_VERSION_URL"] = "off",
                });
            using var output = new StringWriter();
            using var error = new StringWriter();

            int exitCode = await StartCommand.RunAsync(
                new StartCommandOptions(null, null, null, null)
                {
                    ConfigureSocketsHandler = OutboundGuard.Configure,
                },
                host,
                TimeProvider.System,
                output,
                error,
                ct);

            await Assert.That(exitCode).IsEqualTo(1);
            await Assert.That(error.ToString()).Contains("HTTP_PROXY");
            string allOutput = output.ToString() + "\n" + error;
            await Assert.That(allOutput.Contains("u:p", StringComparison.Ordinal)).IsFalse();
            await Assert.That(allOutput.Contains("p@", StringComparison.Ordinal)).IsFalse();
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private static TestHostEnvironment ProxyEnvironment(params (string Name, string Value)[] vars)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["GHCP_EDITOR_VERSION_URL"] = "off",
        };
        foreach ((string name, string value) in vars)
        {
            values[name] = value;
        }

        return new TestHostEnvironment(Path.GetTempPath(), values);
    }

    private static TestHostEnvironment StartProxyEnvironment(
        string home,
        params (string Name, string Value)[] vars)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["GHCP_HOME"] = home,
            ["GHCP_EDITOR_VERSION_URL"] = "off",
        };
        foreach ((string name, string value) in vars)
        {
            values[name] = value;
        }

        return new TestHostEnvironment(home, values);
    }

    private static async Task<(int ExitCode, string Error)> StartWithBannerAndChatAsync(
        HostMockServer mock,
        TestHostEnvironment environment,
        bool proxyEnvFlag,
        CancellationToken ct)
    {
        using var output = new BannerSignalWriter();
        using var error = new StringWriter();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var bound = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> run = StartCommand.RunAsync(
            new StartCommandOptions("127.0.0.1", null, MockCredentials.GitHubToken, mock.Url)
            {
                GitHubBaseUrl = mock.Url,
                ProxyEnv = proxyEnvFlag,
                ConfigureSocketsHandler = OutboundGuard.Configure,
                BindEphemeralPort = url => bound.TrySetResult(url),
            },
            environment,
            TimeProvider.System,
            output,
            error,
            cancellation.Token);

        Task first = await Task.WhenAny(output.Ready, run).WaitAsync(ct);
        if (ReferenceEquals(first, run))
        {
            throw new InvalidOperationException("start exited before banner: " + await run + " stderr: " + error);
        }

        string url = await bound.Task.WaitAsync(ct);
        using var handler = new SocketsHttpHandler { UseProxy = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        byte[] body = await File.ReadAllBytesAsync(
            Path.Combine(HostFixture.ScenariosDirectory(), "s1", "request.json"), ct);
        using var content = new ByteArrayContent(body);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        using HttpResponseMessage response = await client.PostAsync(
            $"{url}/chat/completions", content, ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);

        cancellation.Cancel();
        int exitCode = await run.WaitAsync(ct);
        return (exitCode, error.ToString());
    }

    private sealed class BannerSignalWriter : TextWriter
    {
        private readonly StringBuilder _text = new();
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _signaled;

        public override Encoding Encoding => Encoding.UTF8;

        public Task Ready => _ready.Task;

        public override void Write(char value)
        {
            lock (_text)
            {
                _text.Append(value);
                SignalIfComplete();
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
                SignalIfComplete();
            }
        }

        public override void Write(ReadOnlySpan<char> buffer)
        {
            lock (_text)
            {
                _text.Append(buffer);
                SignalIfComplete();
            }
        }

        private void SignalIfComplete()
        {
            if (!_signaled && _text.ToString().Contains("    claude-haiku-*", StringComparison.Ordinal))
            {
                _signaled = true;
                _ready.TrySetResult();
            }
        }
    }

    private sealed class RealProduct : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly HttpClient _client;

        private RealProduct(WebApplication app, HttpClient client, string url)
        {
            _app = app;
            _client = client;
            Url = url;
        }

        public string Url { get; }

        public static async Task<RealProduct> StartAsync(string mockUrl, IWebProxy? upstreamProxy, CancellationToken ct)
        {
            var options = new GhcpRuntimeOptions
            {
                Host = "127.0.0.1",
                Port = 0,
                GitHubToken = MockCredentials.GitHubToken,
                GitHubApiBaseUrl = new Uri(mockUrl + "/"),
                UpstreamProxy = upstreamProxy,
                ConfigureSocketsHandler = OutboundGuard.Configure,
            };

            WebApplication app;
            try
            {
                app = await Ghcp.Hosting.GhcpApplication.CreateAsync(
                    options,
                    builder => builder.WebHost.UseUrls("http://127.0.0.1:0"),
                    ct);
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException(
                    "product startup failed: " + ex.Message + " inner: " + ex.InnerException,
                    ex);
            }

            await app.StartAsync(ct);

            string url = app.Services
                .GetRequiredService<IServer>()
                .Features
                .Get<IServerAddressesFeature>()!
                .Addresses
                .Single();
            var handler = new SocketsHttpHandler { UseProxy = false };
            var client = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(30) };
            return new RealProduct(app, client, url);
        }

        public async Task SendChatAsync(CancellationToken ct)
        {
            byte[] request = await File.ReadAllBytesAsync(
                Path.Combine(HostFixture.ScenariosDirectory(), "s1", "request.json"), ct);
            using var content = new ByteArrayContent(request);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            HttpResponseMessage response;
            try
            {
                response = await _client.PostAsync(Url + "/chat/completions", content, ct);
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException(
                    "chat failed: " + ex.Message + " inner: " + ex.InnerException,
                    ex);
            }

            await Assert.That((int)response.StatusCode).IsEqualTo(200);
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
