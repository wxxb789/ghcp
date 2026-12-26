using System.Net;
using System.Net.Http;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.StartCommand;
using Ghcp.Hosting;
using Ghcp.MockUpstream;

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

    [Test]
    [Timeout(10_000)]
    public async Task UnsetGitHubUrlsAreBlockedBeforeAnyExternalDnsOrConnect(CancellationToken ct)
    {
        await using var fixture = new UpstreamTransportFixture();
        using var error = new StringWriter();
        var destinations = new List<DnsEndPoint>();
        int code = await StartCommand.RunAsync(new StartCommandOptions(null, null, MockCredentials.GitHubToken, null)
        {
            ConfigureSocketsHandler = handler =>
            {
                OutboundGuard.Configure(handler);
                var guard = handler.ConnectCallback!;
                handler.ConnectCallback = (context, token) =>
                {
                    destinations.Add(context.DnsEndPoint);
                    return guard(context, token);
                };
            },
        }, fixture.Environment(new()), TimeProvider.System, TextWriter.Null, error, ct);

        await Assert.That(code).IsEqualTo(1);
        await Assert.That(destinations.SequenceEqual(new[] { new DnsEndPoint("api.github.com", 443) })).IsTrue();
        await Assert.That(error.ToString().ReplaceLineEndings("\n")).IsEqualTo(
            "ghcp: warning: Dashboard named-account migration is unavailable while a process-wide GitHub token or GHE tenant override is active.\n"
            + "ghcp: token exchange failed: GitHub API unreachable\n");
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
