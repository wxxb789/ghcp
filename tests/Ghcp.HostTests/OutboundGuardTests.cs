using System.Net;
using System.Net.Http;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Hosting;

namespace Ghcp.HostTests;

public sealed class OutboundGuardTests
{
    [Test]
    [Arguments("http://192.0.2.1:9/")]
    [Arguments("http://non-loopback.invalid/")]
    public async Task NonLoopbackDestinationsAreBlocked(string url)
    {
        var handler = new SocketsHttpHandler { UseProxy = false };
        OutboundGuard.Configure(handler);
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };

        Exception? caught = null;
        try
        {
            using HttpResponseMessage response = await client.GetAsync(url);
        }
        catch (Exception ex)
        {
            caught = ex;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(FindGuardFailure(caught!)).IsNotNull();
    }

    [Test]
    public async Task ProductHttpClientAppliesTheConfiguredSocketsHandler()
    {
        var options = new GhcpRuntimeOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            GitHubToken = "ghu_FAKE_guard_0001",
            GitHubApiBaseUrl = new Uri("http://127.0.0.1:9/"),
            ConfigureSocketsHandler = handler => handler.ConnectCallback = (_, _) =>
                throw new InvalidOperationException(OutboundGuard.Marker),
        };

        Exception? caught = null;
        try
        {
            await GhcpApplication.CreateAsync(options, configureBuilder: null, CancellationToken.None);
        }
        catch (Exception ex)
        {
            caught = ex;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(caught is CopilotTokenExchangeException).IsTrue();
        await Assert.That(FindGuardFailure(caught!)).IsNotNull();
    }

    private static Exception? FindGuardFailure(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is InvalidOperationException
                && current.Message.StartsWith(OutboundGuard.Marker, StringComparison.Ordinal))
            {
                return current;
            }
        }

        return null;
    }
}
