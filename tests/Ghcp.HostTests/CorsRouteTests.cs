using System.Net;
using System.Text.Json;
using Ghcp.Features.RequestActivity;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class CorsRouteTests
{
    private const string LoopbackOrigin = "http://localhost:3000";
    private const string ForeignOrigin = "https://evil.example";
    private const string PreflightVary = "Origin, Access-Control-Request-Method, Access-Control-Request-Headers";

    private static Task<HttpResponseMessage> SendAsync(
        TestApp app,
        HttpMethod method,
        string path,
        string? origin,
        IReadOnlyDictionary<string, string>? extra = null,
        CancellationToken ct = default)
    {
        Dictionary<string, string>? headers = null;
        if (origin is not null || extra is not null)
        {
            headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (origin is not null)
            {
                headers["origin"] = origin;
            }

            if (extra is not null)
            {
                foreach (KeyValuePair<string, string> pair in extra)
                {
                    headers[pair.Key] = pair.Value;
                }
            }
        }

        return RecoveryRouteProbe.SendAsync(app, method, path, null, ct, headers);
    }

    [Test]
    public async Task LoopbackOriginGrantedWithVaryAndNoCredentials(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        using HttpResponseMessage response = await SendAsync(app, HttpMethod.Get, "/health", LoopbackOrigin, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(Header(response, "access-control-allow-origin")).IsEqualTo(LoopbackOrigin);
        await Assert.That(Header(response, "vary")).IsEqualTo("Origin");
        await Assert.That(response.Headers.Contains("access-control-allow-credentials")).IsFalse();
    }

    [Test]
    public async Task ForeignOriginGetsNoGrant(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        using HttpResponseMessage response = await SendAsync(app, HttpMethod.Get, "/health", ForeignOrigin, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(Header(response, "access-control-allow-origin")).IsNull();
        await Assert.That(Header(response, "vary")).IsEqualTo("Origin");
    }

    [Test]
    public async Task NullOriginGetsNoGrant(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        using HttpResponseMessage response = await SendAsync(app, HttpMethod.Get, "/health", "null", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(Header(response, "access-control-allow-origin")).IsNull();
        await Assert.That(Header(response, "vary")).IsEqualTo("Origin");
    }

    [Test]
    public async Task PublicPreflightReturns204WithFallbackAndEchoedHeaders(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        using (HttpResponseMessage fallback = await SendAsync(
            app,
            HttpMethod.Options,
            "/v1/messages",
            LoopbackOrigin,
            extra: null,
            ct))
        {
            await Assert.That((int)fallback.StatusCode).IsEqualTo(204);
            await Assert.That(Header(fallback, "access-control-allow-origin")).IsEqualTo(LoopbackOrigin);
            await Assert.That(Header(fallback, "vary")).IsEqualTo(PreflightVary);
            await Assert.That(Header(fallback, "access-control-allow-methods")).IsEqualTo("GET, POST, DELETE, OPTIONS");
            await Assert.That(Header(fallback, "access-control-allow-headers"))
                .IsEqualTo("content-type, authorization, anthropic-version, x-api-key");
            await Assert.That(Header(fallback, "access-control-max-age")).IsEqualTo("600");
            await Assert.That(fallback.Headers.Contains("access-control-allow-credentials")).IsFalse();
        }

        using HttpResponseMessage echoed = await SendAsync(
            app,
            HttpMethod.Options,
            "/v1/messages",
            LoopbackOrigin,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["access-control-request-method"] = "PATCH",
                ["access-control-request-headers"] = "x-custom, content-type",
            },
            ct);
        await Assert.That((int)echoed.StatusCode).IsEqualTo(204);
        await Assert.That(Header(echoed, "access-control-allow-methods")).IsEqualTo("PATCH");
        await Assert.That(Header(echoed, "access-control-allow-headers")).IsEqualTo("x-custom, content-type");
        await Assert.That(Header(echoed, "access-control-max-age")).IsEqualTo("600");

        TestServer server = (TestServer)app.Services.GetRequiredService<IServer>();
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var responseBody = new MemoryStream();
        HttpContext asterisk = await server.SendAsync(
            context =>
            {
                context.Request.Method = HttpMethods.Options;
                context.Request.Path = string.Empty;
                context.Request.Scheme = "http";
                context.Request.Host = new HostString("localhost", 4141);
                context.Request.Headers.Origin = LoopbackOrigin;
                IHttpRequestFeature? feature = context.Features.Get<IHttpRequestFeature>();
                if (feature is not null)
                {
                    feature.RawTarget = "*";
                }

                context.Response.Body = responseBody;
                context.Response.OnCompleted(() =>
                {
                    completed.TrySetResult();
                    return Task.CompletedTask;
                });
            },
            ct);
        await completed.Task.WaitAsync(ct);
        await Assert.That(asterisk.Response.StatusCode).IsEqualTo(404);
        await Assert.That(asterisk.Response.Headers.ContainsKey("Access-Control-Allow-Origin")).IsFalse();
        await Assert.That(asterisk.Response.Headers.ContainsKey("Vary")).IsFalse();
        responseBody.Position = 0;
        using JsonDocument error = await JsonDocument.ParseAsync(responseBody, cancellationToken: ct);
        await Assert.That(error.RootElement.GetProperty("error").GetProperty("type").GetString())
            .IsEqualTo("not_found_error");
    }

    [Test]
    public async Task ForeignPreflightReturns204WithoutGrant(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        using HttpResponseMessage response = await SendAsync(
            app,
            HttpMethod.Options,
            "/v1/messages",
            ForeignOrigin,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["access-control-request-method"] = "POST",
            },
            ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(204);
        await Assert.That(Header(response, "access-control-allow-origin")).IsNull();
        await Assert.That(Header(response, "access-control-max-age")).IsEqualTo("600");
        await Assert.That(Header(response, "vary")).IsEqualTo(PreflightVary);
    }

    [Test]
    public async Task ProtectedPathsGetNoCorsAndNoPreflight(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        foreach (string path in new[] { "/dashboard", "/dashboard/", "/dashboard/api/overview", "/token", "/token/", "/usage", "/usage/" })
        {
            using HttpResponseMessage get = await SendAsync(app, HttpMethod.Get, path, LoopbackOrigin, ct: ct);
            await Assert.That(Header(get, "access-control-allow-origin")).IsNull().Because(path);
            await Assert.That(Header(get, "vary") ?? string.Empty).DoesNotContain("Origin").Because(path);
        }

        foreach (string path in new[] { "/dashboard", "/token", "/usage" })
        {
            using HttpResponseMessage preflight = await SendAsync(
                app,
                HttpMethod.Options,
                path,
                LoopbackOrigin,
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["access-control-request-method"] = "POST",
                },
                ct);
            await Assert.That((int)preflight.StatusCode).IsNotEqualTo(204).Because(path);
            await Assert.That(Header(preflight, "access-control-allow-origin")).IsNull().Because(path);
            await Assert.That(Header(preflight, "access-control-max-age")).IsNull().Because(path);
        }
    }

    [Test]
    public async Task DashboardOptionsNotPermissive(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        using HttpResponseMessage preflight = await SendAsync(
            app,
            HttpMethod.Options,
            "/dashboard/api/overview",
            LoopbackOrigin,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["access-control-request-method"] = "GET",
            },
            ct);
        await Assert.That((int)preflight.StatusCode).IsNotEqualTo(204);
        await Assert.That(Header(preflight, "access-control-allow-origin")).IsNull();
        await Assert.That(Header(preflight, "access-control-max-age")).IsNull();

        using HttpResponseMessage get = await SendAsync(app, HttpMethod.Get, "/dashboard/api/overview", LoopbackOrigin, ct: ct);
        await Assert.That((int)get.StatusCode).IsEqualTo(403);
        await Assert.That(Header(get, "access-control-allow-origin")).IsNull();
    }

    [Test]
    public async Task UnknownHost421HasNoCors(CancellationToken ct)
    {
        await using RoutedHostApp app = await RoutedHostApp.StartAsync(
            [RoutedHostApp.Account("a"), RoutedHostApp.Account("b")]);
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/health");
        request.Headers.TryAddWithoutValidation("Host", "unknown.localhost");
        request.Headers.TryAddWithoutValidation("Origin", LoopbackOrigin);
        using HttpResponseMessage response = await app.Client.SendAsync(request, ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(421);
        await Assert.That(Header(response, "access-control-allow-origin")).IsNull();
        await Assert.That(Header(response, "vary") ?? string.Empty).DoesNotContain("Origin");
    }

    [Test]
    public async Task PreflightsLeaveNoActivityRecord(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync();
        using HttpResponseMessage preflight = await SendAsync(
            app,
            HttpMethod.Options,
            "/v1/messages",
            LoopbackOrigin,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["access-control-request-method"] = "POST",
            },
            ct);
        await Assert.That((int)preflight.StatusCode).IsEqualTo(204);
        RequestActivityStore store = app.Services.GetRequiredService<RequestActivityStore>();
        RequestActivitySnapshot snapshot = store.Snapshot();
        await Assert.That(snapshot.Active).IsEmpty();
        await Assert.That(snapshot.Recent).IsEmpty();
        await Assert.That(snapshot.Totals).IsEqualTo(new RequestActivityTotals(0, 0, 0, 0));
        await Assert.That(store.Capacity).IsEqualTo(256);
    }
}
