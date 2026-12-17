using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.StartCommand;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

/// <summary>
/// A 200 catalog whose `data` array holds a `null` entry: ghc-proxy's `cacheModels` throws a TypeError on
/// `model.id`, so startup exits 1 and the lazy `/models` load gives the 500 error envelope, never a
/// NullReferenceException escaping the command or the endpoint.
/// </summary>
public sealed class CatalogNullEntryTests
{
    private const string NullEntryCatalog = """{"data":[null]}""";

    [Test]
    [Timeout(30_000)]
    public async Task StartupWithANullCatalogEntryExitsOneWithTheReason(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        mock.Control.SetModelsBody(NullEntryCatalog);
        using var output = new StringWriter();
        using var error = new StringWriter();
        string home = HostFixture.NewTempDirectory("ghcp-catalog-null");

        try
        {
            var environment = new TestHostEnvironment(home, new() { ["GHCP_HOME"] = home });
            int exitCode = await StartCommand.RunAsync(
                new StartCommandOptions("127.0.0.1", null, MockCredentials.GitHubToken, mock.Url)
                {
                    GitHubBaseUrl = mock.Url,
                    ConfigureSocketsHandler = OutboundGuard.Configure,
                },
                environment,
                TimeProvider.System,
                output,
                error,
                ct);

            await Assert.That(exitCode).IsEqualTo(1);
            await Assert.That(error.ToString()).IsEqualTo(
                "ghcp: the model catalog has a null entry" + Environment.NewLine);
            await Assert.That(output.ToString()).IsEmpty();
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Test]
    [Timeout(30_000)]
    public async Task LazyModelsLoadOfANullEntryGivesTheErrorEnvelope(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        // An empty catalog loads at startup (no entries to index) and leaves the cache cold, so the
        // first /models call fetches again and sees the null entry.
        mock.Control.SetModelsBody("""{"data":[]}""");
        await using CatalogProduct product = await CatalogProduct.StartAsync(mock.Url);
        mock.Control.SetModelsBody(NullEntryCatalog);

        using var handler = new SocketsHttpHandler { UseProxy = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        using HttpResponseMessage response = await client.GetAsync($"{product.Url}/models", ct);
        string body = await response.Content.ReadAsStringAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(500);
        await Assert.That(body).IsEqualTo(
            """{"error":{"message":"the model catalog has a null entry","type":"error"}}""");
    }

    private sealed class CatalogProduct : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private CatalogProduct(WebApplication app, string url)
        {
            _app = app;
            Url = url;
        }

        public string Url { get; }

        public static async Task<CatalogProduct> StartAsync(string mockUrl)
        {
            var options = new GhcpRuntimeOptions
            {
                Host = "127.0.0.1",
                Port = 0,
                GitHubToken = MockCredentials.GitHubToken,
                GitHubApiBaseUrl = new Uri(mockUrl.EndsWith('/') ? mockUrl : mockUrl + "/"),
                ConfigureSocketsHandler = OutboundGuard.Configure,
                ConsoleOut = TextWriter.Null,
                ConsoleError = TextWriter.Null,
            };

            WebApplication app = await Ghcp.Hosting.GhcpApplication.CreateAsync(
                options,
                builder => builder.WebHost.UseUrls("http://127.0.0.1:0"),
                CancellationToken.None);
            await app.StartAsync();
            string url = app.Services
                .GetRequiredService<IServer>()
                .Features
                .Get<IServerAddressesFeature>()!
                .Addresses
                .Single();
            return new CatalogProduct(app, url);
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
