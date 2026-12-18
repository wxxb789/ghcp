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
/// An in-process product host on a real loopback Kestrel, with every upstream call pointed at a loopback
/// mock, for the `/models` tests that need a cold catalog cache they can refill.
/// </summary>
internal sealed class CatalogProduct : IAsyncDisposable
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
