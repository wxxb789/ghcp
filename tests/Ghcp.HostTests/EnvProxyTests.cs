using System.Net;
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
    [Test]
    public async Task ProxyFromEnvironmentRoutesTheExchangeCatalogAndChatThroughTheStub()
    {
        await using RealMock mock = await RealMock.StartAsync();
        await using MockConnectProxy proxy = MockConnectProxy.Start(0, NewProxyLog());

        try
        {
            TestHostEnvironment environment = ProxyEnvironment(("HTTP_PROXY", $"http://127.0.0.1:{proxy.Port}"));

            await using RealProduct product = await RealProduct.StartAsync(mock.Url, EnvProxy.Create(environment));
            await product.SendChatAsync();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                ex.Message + " | entries: " + string.Join(",", proxy.Entries.Select(e => e.Method + " " + e.Authority)),
                ex);
        }

        await Assert.That(proxy.Entries.Any(e => e.Authority == mock.Authority)).IsTrue();
        await Assert.That(mock.Control.GetPathCount(MockEndpointMap.TokenPath)).IsEqualTo(1);
        await Assert.That(mock.Control.GetPathCount(MockEndpointMap.ModelsPath)).IsEqualTo(1);
        await Assert.That(mock.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(1);
    }

    [Test]
    public async Task NoProxyMatchLeavesTheStubLogEmpty()
    {
        await using RealMock mock = await RealMock.StartAsync();
        await using MockConnectProxy proxy = MockConnectProxy.Start(0, NewProxyLog());

        TestHostEnvironment environment = ProxyEnvironment(
            ("HTTP_PROXY", $"http://127.0.0.1:{proxy.Port}"),
            ("NO_PROXY", mock.Authority));

        await using RealProduct product = await RealProduct.StartAsync(mock.Url, EnvProxy.Create(environment));
        await product.SendChatAsync();

        await Assert.That(proxy.Entries.Count).IsEqualTo(0);
    }

    [Test]
    public async Task OffModeNeverReadsTheProxyVariables()
    {
        await using RealMock mock = await RealMock.StartAsync();
        await using MockConnectProxy proxy = MockConnectProxy.Start(0, NewProxyLog());

        await using RealProduct product = await RealProduct.StartAsync(mock.Url, upstreamProxy: null);
        await product.SendChatAsync();

        await Assert.That(proxy.Entries.Count).IsEqualTo(0);
    }

    [Test]
    public async Task UserInfoReachesTheStubAsBasicProxyAuthorization()
    {
        await using RealMock mock = await RealMock.StartAsync();
        await using MockConnectProxy proxy = MockConnectProxy.Start(
            0,
            NewProxyLog(),
            requiredAuthorization: "Basic dTpw");

        TestHostEnvironment environment = ProxyEnvironment(
            ("HTTP_PROXY", $"http://u:p@127.0.0.1:{proxy.Port}"));

        await using RealProduct product = await RealProduct.StartAsync(mock.Url, EnvProxy.Create(environment));
        await product.SendChatAsync();

        await Assert.That(proxy.Entries.Any(e => e.ProxyAuthorization == "Basic dTpw")).IsTrue();
    }

    [Test]
    [Arguments("socks5://127.0.0.1:1")]
    [Arguments("socks4://h:1")]
    [Arguments("::bad")]
    public async Task BadProxyVariablesExitOneNamingTheVariableWithoutUserInfo(string value)
    {
        string home = NewTempDirectory();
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
                new StartCommandOptions(null, null, null, null),
                host,
                TimeProvider.System,
                output,
                error,
                CancellationToken.None);

            await Assert.That(exitCode).IsEqualTo(1);
            await Assert.That(error.ToString()).Contains("HTTP_PROXY");
            await Assert.That(error.ToString().Contains("u:p", StringComparison.Ordinal)).IsFalse();
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    private static string NewProxyLog()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"ghcp-proxy-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "proxy.jsonl");
    }

    private static string NewTempDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"ghcp-envproxy-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static TestHostEnvironment ProxyEnvironment(params (string Name, string Value)[] vars)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string name, string value) in vars)
        {
            values[name] = value;
        }

        return new TestHostEnvironment(Path.GetTempPath(), values);
    }

    private sealed class RealMock : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private RealMock(WebApplication app, string url, MockControlState control)
        {
            _app = app;
            Url = url;
            Control = control;
        }

        public string Url { get; }

        public MockControlState Control { get; }

        public string Authority => new Uri(Url).Authority;

        public static async Task<RealMock> StartAsync()
        {
            int port = FindFreePort();
            var options = new MockUpstreamOptions
            {
                Port = port,
                ScenariosDirectory = HostFixture.ScenariosDirectory(),
            };

            WebApplication app = MockUpstreamApplication.Create(
                options,
                builder => builder.WebHost.UseUrls($"http://127.0.0.1:{port}"));
            await app.StartAsync();
            string url = $"http://127.0.0.1:{port}";
            return new RealMock(app, url, app.Services.GetRequiredService<MockControlState>());
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        internal static string Address(WebApplication app) =>
            app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

        private static int FindFreePort()
        {
            var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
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

        public static async Task<RealProduct> StartAsync(string mockUrl, IWebProxy? upstreamProxy)
        {
            var options = new GhcpRuntimeOptions
            {
                Host = "127.0.0.1",
                Port = 0,
                GitHubToken = MockCredentials.GitHubToken,
                GitHubApiBaseUrl = new Uri(mockUrl + "/"),
                UpstreamProxy = upstreamProxy,
            };

            WebApplication app;
            try
            {
                app = await Ghcp.Hosting.GhcpApplication.CreateAsync(
                    options,
                    builder => builder.WebHost.UseUrls("http://127.0.0.1:0"),
                    CancellationToken.None);
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException(
                    "product startup failed: " + ex.Message + " inner: " + ex.InnerException,
                    ex);
            }

            await app.StartAsync();

            var handler = new SocketsHttpHandler { UseProxy = false };
            var client = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(30) };
            return new RealProduct(app, client, RealMock.Address(app));
        }

        public async Task SendChatAsync()
        {
            byte[] request = await File.ReadAllBytesAsync(
                Path.Combine(HostFixture.ScenariosDirectory(), "s1", "request.json"));
            using var content = new ByteArrayContent(request);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            HttpResponseMessage response;
            try
            {
                response = await _client.PostAsync(Url + "/chat/completions", content);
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
