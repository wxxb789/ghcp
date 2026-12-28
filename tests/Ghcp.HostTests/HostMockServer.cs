using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

/// <summary>A real loopback Kestrel mock upstream, reachable by product SocketsHttpHandler clients.</summary>
public sealed class HostMockServer : IAsyncDisposable
{
    private readonly WebApplication _app;

    private HostMockServer(WebApplication app, string url, MockControlState control, MockStreamGate gate)
    {
        _app = app;
        Url = url;
        Control = control;
        Gate = gate;
    }

    public string Url { get; }

    public string Authority => new Uri(Url).Authority;

    public MockControlState Control { get; }

    public MockStreamGate Gate { get; }

    public static async Task<HostMockServer> StartAsync(
        bool holdStream = false,
        string? apiBaseOverrideSuffix = null,
        string? acceptedGitHubToken = null,
        IReadOnlyList<MockAccount>? accounts = null,
        string? captureDirectory = null,
        string? deviceScript = null,
        bool omitEndpointsApi = false,
        int? tlsFrontPort = null,
        string? tlsFrontDirectory = null,
        bool stampEvents = false)
    {
        var options = new MockUpstreamOptions
        {
            Port = 0,
            ScenariosDirectory = HostFixture.ScenariosDirectory(),
            HoldStreamUntilReleased = holdStream,
            ApiBaseSuffix = apiBaseOverrideSuffix ?? "",
            AcceptedGitHubToken = acceptedGitHubToken,
            Accounts = accounts ?? [],
            CaptureDirectory = captureDirectory,
            DeviceScript = deviceScript,
            OmitEndpointsApi = omitEndpointsApi,
            TlsFrontPort = tlsFrontPort,
            TlsFrontDirectory = tlsFrontDirectory,
            StampEvents = stampEvents,
        };

        WebApplication app = MockUpstreamApplication.Create(options, configureBuilder: null);
        await app.StartAsync();
        string url = app.Services
            .GetRequiredService<IServer>()
            .Features
            .Get<IServerAddressesFeature>()!
            .Addresses
            .Single();
        return new HostMockServer(
            app,
            url,
            app.Services.GetRequiredService<MockControlState>(),
            app.Services.GetRequiredService<MockStreamGate>());
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
