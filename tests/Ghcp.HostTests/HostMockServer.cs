using System.Net;
using System.Net.Sockets;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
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

    public MockControlState Control { get; }

    public MockStreamGate Gate { get; }

    public static async Task<HostMockServer> StartAsync(
        bool holdStream = false,
        string? apiBaseOverrideSuffix = null,
        string? acceptedGitHubToken = null)
    {
        int port = FindFreePort();
        var options = new MockUpstreamOptions
        {
            Port = port,
            ScenariosDirectory = HostFixture.ScenariosDirectory(),
            HoldStreamUntilReleased = holdStream,
            ApiBaseOverride = apiBaseOverrideSuffix is null
                ? null
                : MockUpstreamApplication.BuildUrl(port) + apiBaseOverrideSuffix,
            AcceptedGitHubToken = acceptedGitHubToken,
        };

        WebApplication app = MockUpstreamApplication.Create(
            options,
            builder => builder.WebHost.UseUrls(MockUpstreamApplication.BuildUrl(port)));
        await app.StartAsync();
        return new HostMockServer(
            app,
            MockUpstreamApplication.BuildUrl(port),
            app.Services.GetRequiredService<MockControlState>(),
            app.Services.GetRequiredService<MockStreamGate>());
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private static int FindFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
