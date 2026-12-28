using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ghcp.Features.RequestActivity;
using Ghcp.Kernel.RequestBody;
using Ghcp.MockUpstream;
using Microsoft.Extensions.DependencyInjection;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class SystemOneRouteTests
{
    private const string Catalog = """
        {"data":[
          {"id":"mock.systemone","supported_endpoints":["/v1/systemone"]},
          {"id":"mock.decisions","supported_endpoints":["/v1/decisions"]}
        ]}
        """;

    private const string Questions = """{"q0":{"type":"noul","instructions":"q"}}""";
    private const string ValidResponse = """{"model":"mock.systemone","answers":{"q0":{"type":"noul","noul":0.5}},"usage":{"input_tokens":1,"output_tokens":2}}""";

    private static string RequestJson(
        string model,
        string state = "\"hello\"",
        string questions = Questions) =>
        "{\"model\":\"" + model + "\",\"state\":" + state + ",\"questions\":" + questions + "}";

    private static async Task<HttpResponseMessage> PostAsync(
        TestApp app,
        string body,
        string path = "/systemone",
        string? callerRequestId = null,
        CancellationToken ct = default)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        if (callerRequestId is not null)
        {
            request.Headers.TryAddWithoutValidation("x-request-id", callerRequestId);
        }

        return await app.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static async Task<ObservedRequest> WaitForRecentAsync(TestApp app, CancellationToken ct)
    {
        RequestActivityStore store = app.Services.GetRequiredService<RequestActivityStore>();
        for (int index = 0; index < 10_000; index++)
        {
            ct.ThrowIfCancellationRequested();
            RequestActivitySnapshot snapshot = store.Snapshot();
            if (snapshot.Recent.Count > 0 && snapshot.Active.Count == 0)
            {
                return snapshot.Recent[0];
            }

            await Task.Yield();
        }

        throw new InvalidOperationException("expected a recent request record");
    }

    private static Dictionary<string, string> Diagnostics() => new(StringComparer.Ordinal)
    {
        ["x-request-id"] = "mock-correlation-0001",
        ["retry-after"] = "5",
        ["x-github-request-id"] = "gh-0014b",
        ["x-ratelimit-remaining"] = "42",
        ["x-ratelimit-limit"] = "100",
    };

    [Test]
    public async Task DirectRequestForwardsModelRewritten(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var capture = new UpstreamRequestCapture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock, modelsBody: Catalog, wrapPrimary: capture.Wrap);
        app.Control.SetScript(MockEndpointMap.SystemOnePath, new MockScriptStep(Body: ValidResponse));
        using HttpResponseMessage response = await PostAsync(app, RequestJson("mock-systemone"), ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(await response.Content.ReadAsStringAsync(ct)).IsEqualTo(ValidResponse);
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("application/json");
        UpstreamRequestCapture.CapturedUpstreamRequest upstream = capture.One(MockEndpointMap.SystemOnePath);
        await Assert.That(upstream.Method).IsEqualTo("POST");
        await Assert.That(upstream.Header("Authorization")).StartsWith("Bearer ");
        await Assert.That(upstream.Text).IsEqualTo(RequestJson("mock.systemone"));
    }

    [Test]
    public async Task CatalogLoadsWhenEmpty(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock, modelsBody: """{"data":[]}""");
        app.Control.SetScript(MockEndpointMap.ModelsPath, new MockScriptStep(Body: Catalog));
        app.Control.SetScript(MockEndpointMap.SystemOnePath, new MockScriptStep(Body: ValidResponse));
        using HttpResponseMessage response = await PostAsync(app, RequestJson("mock-systemone"), ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ModelsPath)).IsEqualTo(2);
    }

    [Test]
    public async Task EndpointNotAdvertisedMessage(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog);
        foreach (string model in new[] { "mock-decisions", "missing-model" })
        {
            using HttpResponseMessage response = await PostAsync(app, RequestJson(model), ct: ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(400).Because(model);
            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            JsonElement error = document.RootElement.GetProperty("error");
            await Assert.That(error.GetProperty("message").GetString())
                .IsEqualTo("The selected model does not support the systemone endpoint.");
            await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
            await Assert.That(error.GetProperty("param").GetString()).IsEqualTo("model");
        }

        await Assert.That(app.Control.GetPathCount(MockEndpointMap.SystemOnePath)).IsEqualTo(0);
    }

    [Test]
    public async Task ValidationStrictUnknownRejected(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog);
        using HttpResponseMessage response = await PostAsync(
            app, "{\"model\":\"mock-systemone\",\"state\":\"x\",\"questions\":" + Questions + ",\"extra\":true}", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        JsonElement error = document.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("message").GetString()).IsEqualTo("Invalid request payload");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
        await Assert.That(error.GetProperty("param").GetString()).IsEqualTo("systemone");
        JsonElement detail = error.GetProperty("details")[0];
        await Assert.That(detail.GetProperty("path").GetArrayLength()).IsEqualTo(0);
        await Assert.That(detail.GetProperty("message").GetString()).IsEqualTo("Unrecognized key: \"extra\"");
        await Assert.That(detail.GetProperty("code").GetString()).IsEqualTo("unrecognized_keys");
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.SystemOnePath)).IsEqualTo(0);
    }

    [Test]
    public async Task StateAndQuestionsForwardedVerbatim(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var capture = new UpstreamRequestCapture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock, modelsBody: Catalog, wrapPrimary: capture.Wrap);
        app.Control.SetScript(MockEndpointMap.SystemOnePath, new MockScriptStep(Body: ValidResponse));
        const string request =
            """{ "model" : "mock.systemone", "state": { "b": 1e2, "a" : [true, null] }, "questions": {"q0": {"type":"noul","instructions":"q"}} }""";
        using HttpResponseMessage response = await PostAsync(app, request, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(capture.One(MockEndpointMap.SystemOnePath).Text).IsEqualTo(request);
    }

    [Test]
    public async Task ResponseValidatedAndModelEchoed(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog);
        const string upstream =
            """{ "model" : "mock.systemone", "answers": {"q0": {"type":"noul","noul":0.5}}, "usage": {"input_tokens":1,"output_tokens":2} }""";
        app.Control.SetScript(MockEndpointMap.SystemOnePath, new MockScriptStep(Body: upstream));
        using HttpResponseMessage response = await PostAsync(app, RequestJson("mock-systemone"), ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        string body = await response.Content.ReadAsStringAsync(ct);
        await Assert.That(body).IsEqualTo(upstream);
        using JsonDocument document = JsonDocument.Parse(body);
        await Assert.That(document.RootElement.GetProperty("model").GetString()).IsEqualTo("mock.systemone");
    }

    [Test]
    public async Task ResponseUnknownFieldsPreservedRaw(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog);
        const string upstream =
            """{"model":"mock.systemone","extraRoot":{"n":1e2},"answers":{"q0":{"type":"noul","noul":0.5,"unknown":{"z":true}}},"usage":{"input_tokens":1,"output_tokens":2,"extra":"x"}}""";
        app.Control.SetScript(MockEndpointMap.SystemOnePath, new MockScriptStep(Body: upstream));
        using HttpResponseMessage response = await PostAsync(app, RequestJson("mock-systemone"), ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(await response.Content.ReadAsStringAsync(ct)).IsEqualTo(upstream);
    }

    [Test]
    public async Task InvalidBoxResponseReturns502(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog);
        app.Control.SetScript(MockEndpointMap.SystemOnePath, new MockScriptStep(
            Body: """{"model":"mock.systemone","answers":{"q0":{"type":"box","box":{"top":10,"bottom":5,"left":0,"right":1},"confidence":null}},"usage":{"input_tokens":1,"output_tokens":2}}"""));
        using HttpResponseMessage response = await PostAsync(app, RequestJson("mock-systemone"), ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(502);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        JsonElement error = document.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("message").GetString())
            .IsEqualTo("Upstream System One response has an invalid answer.");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("translation_error");
        await Assert.That(error.GetProperty("code").GetString()).IsEqualTo("invalid_upstream_systemone_response");
    }

    [Test]
    public async Task MissingAnswersReturns502(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog);
        app.Control.SetScript(MockEndpointMap.SystemOnePath, new MockScriptStep(
            Body: """{"model":"mock.systemone","answers":{"q1":{"type":"noul","noul":0.5}},"usage":{"input_tokens":1,"output_tokens":2}}"""));
        using HttpResponseMessage response = await PostAsync(app, RequestJson("mock-systemone"), ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(502);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        JsonElement error = document.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("message").GetString())
            .IsEqualTo("Upstream System One response has missing or extra answers.");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("translation_error");
        await Assert.That(error.GetProperty("code").GetString()).IsEqualTo("invalid_upstream_systemone_response");
    }

    [Test]
    public async Task UpstreamErrorNormalizedNoEvidence(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock, modelsBody: Catalog, upstreamQueueMaxRetries: 0);
        app.Control.SetScript(MockEndpointMap.SystemOnePath, new MockScriptStep(
            Status: 400,
            Body: """{"detail":[{"loc":["state","secret"],"msg":"bad state","type":"state_error","evidence":{"drop":true}}]}"""));
        using HttpResponseMessage response = await PostAsync(app, RequestJson("mock-systemone"), ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        string text = await response.Content.ReadAsStringAsync(ct);
        await Assert.That(text.Contains("evidence", StringComparison.Ordinal)).IsFalse();
        using JsonDocument document = JsonDocument.Parse(text);
        JsonElement error = document.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("message").GetString())
            .IsEqualTo("Failed to create System One response");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
        await Assert.That(error.GetProperty("param").GetString()).IsEqualTo("state.secret");
        await Assert.That(error.GetProperty("code").GetString()).IsEqualTo("upstream_validation_error");
        JsonElement detail = error.GetProperty("details")[0];
        await Assert.That(detail.GetProperty("path").GetString()).IsEqualTo("state.secret");
        await Assert.That(detail.GetProperty("message").GetString()).IsEqualTo("bad state");
        await Assert.That(detail.GetProperty("code").GetString()).IsEqualTo("state_error");
    }

    [Test]
    public async Task RetryAfterOnlyOnError(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock, modelsBody: Catalog, upstreamQueueMaxRetries: 0);
        app.Control.SetScript(MockEndpointMap.SystemOnePath, new MockScriptStep(
            Status: 429,
            Headers: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["x-request-id"] = "mock-correlation-0001",
                ["retry-after"] = "6",
                ["x-github-request-id"] = "must-not-copy",
                ["x-ratelimit-remaining"] = "5",
                ["x-ratelimit-limit"] = "10",
            },
            Body: """{"error":{"message":"slow","param":"state.x"}}"""));
        using HttpResponseMessage response = await PostAsync(
            app, RequestJson("mock-systemone"), callerRequestId: "caller-0014b", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(429);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        JsonElement error = document.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("message").GetString()).IsEqualTo("slow");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("rate_limit_error");
        await Assert.That(error.GetProperty("param").GetString()).IsEqualTo("state.x");
        await Assert.That(Header(response, "retry-after")).IsEqualTo("6");
        await Assert.That(Header(response, "x-github-request-id")).IsNull();
        await Assert.That(Header(response, "x-ratelimit-remaining")).IsNull();
        await Assert.That(Header(response, "x-ratelimit-limit")).IsNull();
        await Assert.That(Header(response, "x-request-id")).IsEqualTo("caller-0014b");
    }

    [Test]
    public async Task SuccessDiagnosticsCopied(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog);
        app.Control.SetScript(MockEndpointMap.SystemOnePath, new MockScriptStep(
            Headers: Diagnostics(),
            Body: ValidResponse));
        using HttpResponseMessage response = await PostAsync(
            app, RequestJson("mock-systemone"), callerRequestId: "caller-0014b", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(await response.Content.ReadAsStringAsync(ct)).IsEqualTo(ValidResponse);
        await Assert.That(Header(response, "x-request-id")).IsEqualTo("caller-0014b");
        await Assert.That(Header(response, "retry-after")).IsEqualTo("5");
        await Assert.That(Header(response, "x-github-request-id")).IsEqualTo("gh-0014b");
        await Assert.That(Header(response, "x-ratelimit-remaining")).IsEqualTo("42");
        await Assert.That(Header(response, "x-ratelimit-limit")).IsEqualTo("100");
    }

    [Test]
    public async Task TimeoutReturns504(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Catalog,
            upstreamTimeoutSeconds: 3);
        MockScriptGate gate = app.Control.ScriptGate("systemone-timeout");
        app.Control.SetScript(MockEndpointMap.SystemOnePath, new MockScriptStep(Gate: "systemone-timeout"));
        Task<HttpResponseMessage> pending = PostAsync(app, RequestJson("mock-systemone"), ct: ct);
        try
        {
            await gate.Entered.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(3));
            using HttpResponseMessage response = await pending.WaitAsync(ct);
            await ErrorAsync(response, 504, "timeout_error", TimeoutMessage, ct);
            await gate.Cancelled.WaitAsync(ct);
            await Assert.That(app.Control.GetPathCount(MockEndpointMap.SystemOnePath)).IsEqualTo(1);
        }
        finally
        {
            gate.Release();
        }
    }

    [Test]
    public async Task RateLimitReturns429WithoutUpstream(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Catalog,
            rateLimitSeconds: 30);
        using HttpResponseMessage allowed = await PostAsync(app, RequestJson("mock-systemone"), ct: ct);
        await Assert.That((int)allowed.StatusCode).IsEqualTo(200);
        using HttpResponseMessage limited = await PostAsync(app, RequestJson("mock-systemone"), ct: ct);
        await ErrorAsync(limited, 429, "rate_limit_error", "Rate limit exceeded", ct);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.SystemOnePath)).IsEqualTo(1);
    }

    [Test]
    public async Task RequestActivityRecordsSystemOne(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog);
        app.Control.SetScript(MockEndpointMap.SystemOnePath, new MockScriptStep(Body: ValidResponse));
        using HttpResponseMessage response = await PostAsync(
            app, RequestJson("mock-systemone"), path: "/v1/systemone", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        ObservedRequest recent = await WaitForRecentAsync(app, ct);
        await Assert.That(recent.Endpoint).IsEqualTo("/v1/systemone");
        await Assert.That(recent.RequestedModel).IsEqualTo("mock-systemone");
        await Assert.That(recent.EffectiveModel).IsEqualTo("mock.systemone");
        await Assert.That(recent.Effects.Any(effect => effect.Id == "model.auto_correct" && effect.Count == 1)).IsTrue();
    }

    [Test]
    public async Task BodyCapRejectsOver32Mb(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog);
        byte[] small = Encoding.UTF8.GetBytes(RequestJson("mock-systemone"));
        var content = new ByteArrayContent(small);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        content.Headers.ContentLength = RequestLimits.JsonBytes + 1L;
        using var request = new HttpRequestMessage(HttpMethod.Post, "/systemone") { Content = content };
        using HttpResponseMessage response = await app.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(413);
        await Assert.That(await response.Content.ReadAsStringAsync(ct))
            .IsEqualTo("""{"error":{"message":"Request body too large.","type":"invalid_request_error"}}""");
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.SystemOnePath)).IsEqualTo(0);
    }
}
