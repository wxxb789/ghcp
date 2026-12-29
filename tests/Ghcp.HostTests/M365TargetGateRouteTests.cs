using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.M365Target;
using Ghcp.Features.M365TargetGate;
using Ghcp.Features.RequestActivity;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using static Ghcp.HostTests.FakeM365Broker;

namespace Ghcp.HostTests;

public sealed class M365TargetGateRouteTests
{
    private const string MessagesRequest =
        """{"model":"claude-opus-5.5","max_tokens":64,"messages":[{"role":"user","content":"hi"}]}""";

    private static string Catalog() => M365HostSupport.CatalogJson(("claude-opus-5.5", ["/v1/messages"]));

    private static async Task<HttpResponseMessage> SendResponseAsync(
        TestApp app,
        HttpMethod method,
        string path,
        string host = "localhost",
        string? body = null,
        CancellationToken ct = default)
    {
        var request = new HttpRequestMessage(method, "http://localhost" + path)
        {
            Content = body is null
                ? null
                : new ByteArrayContent(Encoding.UTF8.GetBytes(body))
                {
                    Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json") },
                },
        };
        request.Headers.TryAddWithoutValidation("Host", host);
        return await app.Client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
    }

    private static async Task<(int Status, string Body)> SendAsync(
        TestApp app,
        HttpMethod method,
        string path,
        string host = "localhost",
        string? body = null,
        CancellationToken ct = default)
    {
        using HttpResponseMessage response = await SendResponseAsync(app, method, path, host, body, ct);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    private static async Task AssertGateRefusalAsync(
        TestApp app,
        HttpResponseMessage response,
        string method,
        string path,
        int status,
        CancellationToken ct)
    {
        await Assert.That((int)response.StatusCode).IsEqualTo(status).Because(path);
        await Assert.That(response.Headers.TryGetValues("x-request-id", out IEnumerable<string>? values))
            .IsTrue().Because("gate refusal must carry x-request-id");
        string requestId = values is { } found ? found.Single() : string.Empty;
        await Assert.That(Guid.TryParse(requestId, out _)).IsTrue().Because(requestId);
        RequestActivitySnapshot snapshot = app.Services.GetRequiredService<RequestActivityStore>().Snapshot();
        ObservedRequest? record = snapshot.Recent.SingleOrDefault(entry => entry.RequestId == requestId);
        await Assert.That(record).IsNotNull().Because("gate refusal must be recorded: " + path);
        await Assert.That(record!.Method).IsEqualTo(method).Because(path);
        await Assert.That(record.Endpoint).IsEqualTo(path).Because(path);
        await Assert.That(record.Status).IsEqualTo(status).Because(path);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static async Task<(int Status, string Body)> GetAsync(
        TestApp app, string path, string host = "localhost", CancellationToken ct = default) =>
        await SendAsync(app, HttpMethod.Get, path, host, ct: ct);

    private static async Task<(int Status, string Body)> PostAsync(
        TestApp app, string path, string body, string host = "localhost", CancellationToken ct = default) =>
        await SendAsync(app, HttpMethod.Post, path, host, body, ct);

    private static async Task AssertPeerAsync(IPAddress? peer, CancellationToken ct)
    {
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async([broker], Catalog());
        app.Accessor.Address = peer;
        using HttpResponseMessage response = await SendResponseAsync(app, HttpMethod.Get, "/health", ct: ct);
        int status = (int)response.StatusCode;
        string body = await response.Content.ReadAsStringAsync(ct);
        if (peer is null || !System.Net.IPAddress.IsLoopback(peer))
        {
            await Assert.That(status).IsEqualTo(403).Because(body);
            await Assert.That(body).Contains(M365TargetGatePolicy.PeerRefusalMessage);
            await AssertGateRefusalAsync(app, response, "GET", "/health", 403, ct);
        }
        else
        {
            await Assert.That(status).IsEqualTo(200).Because(body);
        }
    }

    [Test, Timeout(10_000)]
    public async Task LoopbackPeerGets200(CancellationToken ct)
    {
        await AssertPeerAsync(IPAddress.Loopback, ct);
    }

    [Test, Timeout(10_000)]
    public async Task Ipv6LoopbackPeerGets200(CancellationToken ct)
    {
        await AssertPeerAsync(IPAddress.IPv6Loopback, ct);
    }

    [Test, Timeout(10_000)]
    public async Task Ipv4MappedLoopbackPeerGets200(CancellationToken ct)
    {
        await AssertPeerAsync(IPAddress.Loopback.MapToIPv6(), ct);
    }

    [Test, Timeout(10_000)]
    public async Task NonLoopbackPeerGets403(CancellationToken ct)
    {
        await AssertPeerAsync(IPAddress.Parse("192.0.2.10"), ct);
    }

    [Test, Timeout(10_000)]
    public async Task NullPeerFailsClosed403(CancellationToken ct)
    {
        await AssertPeerAsync(null, ct);
    }

    [Test, Timeout(10_000)]
    public async Task TokenRouteRefused400(CancellationToken ct)
    {
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async([broker], Catalog());

        using HttpResponseMessage response = await SendResponseAsync(app, HttpMethod.Get, "/token", ct: ct);
        string body = await response.Content.ReadAsStringAsync(ct);

        await AssertGateRefusalAsync(app, response, "GET", "/token", 400, ct);
        await Assert.That(body).Contains(M365TargetGatePolicy.PathRefusalMessage);
    }

    [Test, Timeout(10_000)]
    public async Task UsageRouteRefused400(CancellationToken ct)
    {
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async([broker], Catalog());

        (int status, string body) = await GetAsync(app, "/usage", ct: ct);

        await Assert.That(status).IsEqualTo(400);
        await Assert.That(body).Contains(M365TargetGatePolicy.PathRefusalMessage);
    }

    [Test, Timeout(10_000)]
    public async Task ResponsesResourceRoutesRefused400(CancellationToken ct)
    {
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async([broker], Catalog());
        foreach (string path in new[] { "/responses/resp_1", "/responses/resp_1/input_items" })
        {
            (int status, string body) = await GetAsync(app, path, ct: ct);
            await Assert.That(status).IsEqualTo(400).Because(path);
            await Assert.That(body).Contains(M365TargetGatePolicy.PathRefusalMessage).Because(path);
        }
    }

    [Test, Timeout(10_000)]
    public async Task ChatCompletionsRefused400(CancellationToken ct)
    {
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async([broker], Catalog());

        (int status, string body) = await PostAsync(app, "/chat/completions", "{}", ct: ct);

        await Assert.That(status).IsEqualTo(400);
        await Assert.That(body).Contains(M365TargetGatePolicy.PathRefusalMessage);
    }

    [Test, Timeout(10_000)]
    public async Task DecisionsAndEmbeddingsRefused400(CancellationToken ct)
    {
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async([broker], Catalog());
        foreach (string path in new[] { "/decisions", "/embeddings", "/v1/embeddings" })
        {
            (int status, string body) = await PostAsync(app, path, "{}", ct: ct);
            await Assert.That(status).IsEqualTo(400).Because(path);
            await Assert.That(body).Contains(M365TargetGatePolicy.PathRefusalMessage).Because(path);
        }
    }

    [Test, Timeout(10_000)]
    public async Task UnknownRouteRefused400(CancellationToken ct)
    {
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async([broker], Catalog());

        (int status, string body) = await GetAsync(app, "/not-a-route", ct: ct);

        await Assert.That(status).IsEqualTo(400);
        await Assert.That(body).Contains(M365TargetGatePolicy.PathRefusalMessage);
    }

    [Test, Timeout(10_000)]
    public async Task AllowedNonInferenceRoutesPassWithoutAcquire(CancellationToken ct)
    {
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async([broker], Catalog());
        int silent = broker.SilentCalls;
        foreach (string path in new[] { "/", "/health", "/models", "/v1/models", "/dashboard", "/dashboard/" })
        {
            (int status, string body) = await GetAsync(app, path, ct: ct);
            await Assert.That(status).IsNotEqualTo(403).Because(path + ": " + body);
            await Assert.That(status).IsNotEqualTo(400).Because(path + ": " + body);
            // Dashboard routes serve the embedded shell (200) or the "not built" page (503); both
            // pass the M365 target gate. Other routes must never answer 503 here.
            bool dashboard = path.StartsWith("/dashboard", StringComparison.Ordinal);
            await Assert.That(dashboard ? status is 200 or 503 : status != 503).IsTrue().Because(path + ": " + body);
        }

        await Assert.That(broker.SilentCalls).IsEqualTo(silent);
    }

    [Test, Timeout(10_000)]
    public async Task UnavailableTargetReacquiresOnceThenServes(CancellationToken ct)
    {
        int attempts = 0;
        var broker = new FakeM365Broker("winrt", TimeProvider.System)
        {
            Acquire = (_, _) =>
            {
                if (Interlocked.Increment(ref attempts) == 1)
                {
                    return ValueTask.FromResult(
                        M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Unavailable, "transient"));
                }

                return ValueTask.FromResult(Token(TimeProvider.System.GetUtcNow().AddHours(1)));
            },
        };
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        await using TestApp app = await M365HostSupport.StartM365Async(
            [broker], Catalog(), wrapPrimary: M365HostSupport.Capture(captured));
        await Assert.That(broker.SilentCalls).IsEqualTo(1);

        (int status, string body) = await PostAsync(app, "/v1/messages", MessagesRequest, ct: ct);

        await Assert.That(status).IsEqualTo(200).Because(body);
        await Assert.That(broker.SilentCalls).IsEqualTo(2);
        await Assert.That(captured.Count(request => request.Path == "/api/v1/llmapi/v1/messages")).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task UnavailableTargetStillUnavailableReturns503(CancellationToken ct)
    {
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        var broker = new FakeM365Broker("winrt", TimeProvider.System)
        {
            Acquire = (_, _) => ValueTask.FromResult(M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Unavailable, "offline")),
        };
        await using TestApp app = await M365HostSupport.StartM365Async(
            [broker], Catalog(), wrapPrimary: M365HostSupport.Capture(captured));
        int before = broker.SilentCalls;

        using HttpResponseMessage response = await SendResponseAsync(app, HttpMethod.Post, "/v1/messages", body: MessagesRequest, ct: ct);
        string body = await response.Content.ReadAsStringAsync(ct);

        await AssertGateRefusalAsync(app, response, "POST", "/v1/messages", 503, ct);
        await Assert.That(body).Contains("The Microsoft 365 target is unavailable:");
        await Assert.That(body).Contains("\"type\":\"error\"");
        await Assert.That(broker.SilentCalls).IsGreaterThan(before);
        await Assert.That(captured.Any(request => request.Path.StartsWith("/api/v1/llmapi/v1/messages", StringComparison.Ordinal))).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NonInferencePathDoesNotReacquireUnavailableTarget(CancellationToken ct)
    {
        var broker = new FakeM365Broker("winrt", TimeProvider.System)
        {
            Acquire = (_, _) => ValueTask.FromResult(M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Unavailable, "offline")),
        };
        await using TestApp app = await M365HostSupport.StartM365Async([broker], Catalog());
        int silent = broker.SilentCalls;
        await Assert.That(silent).IsEqualTo(1);

        (int status, string body) = await GetAsync(app, "/health", ct: ct);

        await Assert.That(status).IsEqualTo(200).Because(body);
        await Assert.That(broker.SilentCalls).IsEqualTo(silent);

        (int modelsStatus, string modelsBody) = await GetAsync(app, "/v1/models", ct: ct);

        await Assert.That(modelsStatus).IsEqualTo(200).Because(modelsBody);
        await Assert.That(modelsBody).Contains("claude-opus-5.5");
        await Assert.That(broker.SilentCalls).IsEqualTo(silent);
    }

    [Test, Timeout(10_000)]
    public async Task RefusalUsesPathErrorDialect(CancellationToken ct)
    {
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async([broker], Catalog());
        app.Accessor.Address = IPAddress.Parse("192.0.2.10");
        (int anthropicStatus, string anthropicBody) = await PostAsync(app, "/v1/messages", MessagesRequest, ct: ct);
        app.Accessor.Address = IPAddress.Loopback;
        (int openAiStatus, string openAiBody) = await GetAsync(app, "/responses/resp_1", ct: ct);

        await Assert.That(anthropicStatus).IsEqualTo(403);
        await Assert.That(anthropicBody).StartsWith("{\"type\":\"error\",");
        await Assert.That(openAiStatus).IsEqualTo(400);
        await Assert.That(openAiBody).DoesNotContain("\"type\":\"error\",\"error\"");
        using JsonDocument anthropic = JsonDocument.Parse(anthropicBody);
        await Assert.That(anthropic.RootElement.GetProperty("error").GetProperty("message").GetString())
            .IsEqualTo(M365TargetGatePolicy.PeerRefusalMessage);
        using JsonDocument openAi = JsonDocument.Parse(openAiBody);
        await Assert.That(openAi.RootElement.TryGetProperty("type", out _)).IsFalse();
        await Assert.That(openAi.RootElement.GetProperty("error").GetProperty("message").GetString())
            .IsEqualTo(M365TargetGatePolicy.PathRefusalMessage);
    }

    [Test, Timeout(10_000)]
    public async Task HostEndpointMapCoverageMatchesAllowlist(CancellationToken ct)
    {
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async([broker], Catalog());
        var builder = (IEndpointRouteBuilder)app.Graph;
        var routes = new List<(string Path, bool Allowed, int? RefusedStatus)>();
        foreach (Endpoint endpoint in builder.DataSources.SelectMany(static source => source.Endpoints))
        {
            if (endpoint is not RouteEndpoint route || route.RoutePattern.RawText is not { } raw)
            {
                continue;
            }

            string sample = SamplePath(raw);
            M365TargetGatePolicy.Refusal? refusal = M365TargetGatePolicy.CheckPath(sample);
            routes.Add((sample, M365TargetGatePolicy.IsAllowedPath(sample), refusal?.Status));
            if (M365TargetGatePolicy.IsAllowedPath(sample))
            {
                await Assert.That(refusal).IsNull().Because(raw);
            }
            else
            {
                await Assert.That(refusal?.Status).IsEqualTo(400).Because(raw);
            }
        }

        await Assert.That(routes.Count).IsGreaterThan(10);
        foreach (string allowed in new[]
                 {
                     "/v1/messages", "/responses", "/health", "/models", "/v1/models", "/dashboard/api/overview",
                 })
        {
            await Assert.That(routes.Any(route => route.Path == allowed && route.Allowed)).IsTrue().Because(allowed);
        }

        foreach (string refused in new[]
                 {
                     "/chat/completions", "/token", "/usage", "/responses/sample", "/responses/sample/input_items",
                 })
        {
            await Assert.That(routes.Any(route => route.Path == refused && !route.Allowed && route.RefusedStatus == 400)).IsTrue()
                .Because(refused);
        }

        await Assert.That(routes.Any(route => route.Path == "/chat/completions" && route.Allowed)).IsFalse();
        await Assert.That(routes.Any(route => route.Path == "/token" && route.Allowed)).IsFalse();
    }

    private static string SamplePath(string raw)
    {
        if (raw == "/")
        {
            return raw;
        }

        var segments = raw.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(static segment => segment.StartsWith('{') ? "sample" : segment);
        return "/" + string.Join('/', segments);
    }

    [Test, Timeout(10_000)]
    public async Task BaseHostnameAnd127AliasUseM365Gate(CancellationToken ct)
    {
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async([broker], Catalog());
        app.Accessor.Address = IPAddress.Parse("192.0.2.10");
        foreach (string host in new[] { "localhost", "m365.localhost", "127.0.0.1" })
        {
            (int status, string body) = await GetAsync(app, "/health", host, ct);
            await Assert.That(status).IsEqualTo(403).Because(host + ": " + body);
            await Assert.That(body).Contains(M365TargetGatePolicy.PeerRefusalMessage).Because(host);
        }

        app.Accessor.Address = IPAddress.Loopback;
        foreach (string host in new[] { "localhost", "m365.localhost", "127.0.0.1" })
        {
            (int status, string body) = await GetAsync(app, "/health", host, ct);
            await Assert.That(status).IsEqualTo(200).Because(host + ": " + body);
        }
    }
}
