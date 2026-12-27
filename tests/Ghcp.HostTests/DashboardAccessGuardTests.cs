using System.Net;
using Ghcp.Features.DashboardBehavior;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class DashboardAccessGuardTests
{
    private const string ForbiddenBody =
        """{"error":{"message":"Dashboard access is restricted to the local machine.","type":"invalid_request_error"}}""";

    private static Task<HttpResponseMessage> SendAsync(
        TestApp app,
        string path,
        string? host = null,
        string? origin = null,
        string? fetchSite = null,
        CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost" + path);
        if (host is not null)
        {
            request.Headers.TryAddWithoutValidation("Host", host);
        }

        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        if (fetchSite is not null)
        {
            request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", fetchSite);
        }

        return app.Client.SendAsync(request, ct);
    }

    private static async Task<HttpResponseMessage> AssertForbiddenBodyAsync(HttpResponseMessage response, string because)
    {
        await Assert.That((int)response.StatusCode).IsEqualTo(403).Because(because);
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("application/json").Because(because);
        await Assert.That(await response.Content.ReadAsStringAsync()).IsEqualTo(ForbiddenBody).Because(because);
        await AssertBaseHeadersAsync(response, because);
        return response;
    }

    private static async Task AssertBaseHeadersAsync(HttpResponseMessage response, string because)
    {
        await Assert.That(Header(response, "cache-control")).IsEqualTo("no-store").Because(because);
        await Assert.That(Header(response, "cross-origin-resource-policy")).IsEqualTo("same-origin").Because(because);
        await Assert.That(Header(response, "referrer-policy")).IsEqualTo("no-referrer").Because(because);
        await Assert.That(Header(response, "x-content-type-options")).IsEqualTo("nosniff").Because(because);
        await Assert.That(Header(response, "x-frame-options")).IsEqualTo("DENY").Because(because);
    }

    [Test]
    public async Task NonLoopbackPeerRejectedWithExactBodyAndHeaders(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        app.Accessor.Address = IPAddress.Parse("203.0.113.5");
        using HttpResponseMessage response = await SendAsync(app, "/dashboard/api/overview", ct: ct);
        await AssertForbiddenBodyAsync(response, "non-loopback peer");
    }

    [Test]
    public async Task MissingPeerRejected(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        app.Accessor.Address = null;
        using HttpResponseMessage response = await SendAsync(app, "/dashboard/api/overview", ct: ct);
        await AssertForbiddenBodyAsync(response, "missing peer");
    }

    [Test]
    public async Task ForeignHostRejected(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        using HttpResponseMessage response = await SendAsync(app, "/dashboard/api/overview", host: "example.com", ct: ct);
        await AssertForbiddenBodyAsync(response, "foreign host");
    }

    [Test]
    public async Task ZeroAddressHostRejected(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        using HttpResponseMessage response = await SendAsync(app, "/dashboard/api/overview", host: "0.0.0.0:4141", ct: ct);
        await AssertForbiddenBodyAsync(response, "0.0.0.0 host");
    }

    [Test]
    public async Task LoopbackHostsAccepted(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock());
        foreach (string host in new[] { "localhost", "a.localhost", "127.0.0.1", "127.0.0.2" })
        {
            using HttpResponseMessage response = await SendAsync(app, "/dashboard/api/overview", host: host, ct: ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(host);
        }
    }

    [Test]
    public async Task CrossSiteFetchSiteRejected(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        foreach (string value in new[] { "cross-site", "same-site", "SAME-SITE" })
        {
            using HttpResponseMessage response = await SendAsync(app, "/dashboard/api/overview", fetchSite: value, ct: ct);
            await AssertForbiddenBodyAsync(response, value);
        }
    }

    [Test]
    public async Task SameOriginNoneAndAbsentFetchSiteAccepted(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock());
        foreach (string? value in new[] { "same-origin", " none ", "Same-Origin", null })
        {
            using HttpResponseMessage response = await SendAsync(app, "/dashboard/api/overview", fetchSite: value, ct: ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(value ?? "absent");
        }
    }

    [Test]
    public async Task ForeignOriginRejected(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        foreach (string origin in new[] { "http://evil.example", "http://localhost:3000" })
        {
            using HttpResponseMessage response = await SendAsync(app, "/dashboard/api/overview", origin: origin, ct: ct);
            await AssertForbiddenBodyAsync(response, origin);
        }
    }

    [Test]
    public async Task MatchingOriginAccepted(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock());
        using HttpResponseMessage response = await SendAsync(app, "/dashboard/api/overview", origin: "http://localhost", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
    }

    [Test]
    public async Task GuardRunsBeforeHandlerAndUpstream(CancellationToken ct)
    {
        int upstreamCalls = 0;
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: Clock(),
            wrapPrimary: inner =>
            {
                var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return new DelegateHttpHandler(async (request, token) =>
                {
                    if (request.RequestUri?.AbsolutePath == "/copilot_internal/user")
                    {
                        Interlocked.Increment(ref upstreamCalls);
                    }

                    return await invoker.SendAsync(request, token);
                });
            });
        Interlocked.Exchange(ref upstreamCalls, 0);
        using (HttpResponseMessage rejected = await SendAsync(app, "/dashboard/api/overview", origin: "http://evil.example", ct: ct))
        {
            await Assert.That((int)rejected.StatusCode).IsEqualTo(403);
        }

        await Assert.That(upstreamCalls).IsEqualTo(0);
        using (HttpResponseMessage accepted = await SendAsync(app, "/dashboard/api/overview", ct: ct))
        {
            await Assert.That((int)accepted.StatusCode).IsEqualTo(200);
        }

        await Assert.That(upstreamCalls).IsEqualTo(1);
    }

    [Test]
    public async Task BaseHeadersOnSuccess403404And500(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: Clock(),
            configureBuilder: builder =>
            {
                builder.Services.RemoveAll<DashboardBehaviorInput>();
                builder.Services.AddSingleton(new DashboardBehaviorInput
                {
                    LiveModelRouting = static () => throw new InvalidOperationException("boom"),
                });
            });

        using (HttpResponseMessage success = await SendAsync(app, "/dashboard/api/overview", ct: ct))
        {
            await Assert.That((int)success.StatusCode).IsEqualTo(200);
            await AssertBaseHeadersAsync(success, "success");
        }

        using (HttpResponseMessage forbidden = await SendAsync(app, "/dashboard/api/models", origin: "http://evil.example", ct: ct))
        {
            await AssertForbiddenBodyAsync(forbidden, "forbidden");
        }

        using (HttpResponseMessage notFound = await SendAsync(app, "/dashboard/api/models?target=missing", ct: ct))
        {
            await Assert.That((int)notFound.StatusCode).IsEqualTo(404);
            await AssertBaseHeadersAsync(notFound, "404");
        }

        using (HttpResponseMessage serverError = await SendAsync(app, "/dashboard/api/behavior", ct: ct))
        {
            await Assert.That((int)serverError.StatusCode).IsEqualTo(500);
            await AssertBaseHeadersAsync(serverError, "500");
            string body = await serverError.Content.ReadAsStringAsync(ct);
            await Assert.That(body.Contains("Dashboard request failed.", StringComparison.Ordinal)).IsTrue();
        }
    }
}
