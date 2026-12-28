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
public sealed class DecisionsRouteTests
{
    private const string Catalog = """
        {"data":[
          {"id":"mock.decisions","supported_endpoints":["/v1/decisions"]},
          {"id":"mock.systemone","supported_endpoints":["/v1/systemone"]},
          {"id":"mock.neither","supported_endpoints":["/chat/completions"]}
        ]}
        """;

    private const string NativeRequest = """{"model":"mock-decisions","input":"x","questions":[{"type":"predicate","instructions":"q"},{"type":"predicate","instructions":"p","name":"keep"}]}""";
    private const string NativeResponse = """{"model":"mock.decisions","usage":{"input_tokens":1,"output_tokens":2},"answers":[{"type":"predicate","name":"q0","probability":0.5},{"type":"predicate","name":"keep","probability":0.25}]}""";
    private const string TranslatedResponse = """{"model":"mock.systemone","answers":{"q0":{"type":"noul","noul":0.75}},"usage":{"input_tokens":3,"output_tokens":4}}""";

    private static string RequestJson(string model, string extra = "") =>
        "{\"model\":\"" + model + "\",\"input\":\"x\",\"questions\":[{\"type\":\"predicate\",\"instructions\":\"q\"}]" + extra + "}";

    private static async Task<HttpResponseMessage> PostAsync(
        TestApp app,
        string body,
        string path = "/decisions",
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
    public async Task NativeModelForwardsBodyWithPlaceholders(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var capture = new UpstreamRequestCapture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock, modelsBody: Catalog, wrapPrimary: capture.Wrap);
        app.Control.SetScript(MockEndpointMap.DecisionsPath, new MockScriptStep(Body: NativeResponse));
        using HttpResponseMessage response = await PostAsync(app, NativeRequest, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        using JsonDocument responseDoc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        await Assert.That(responseDoc.RootElement.GetProperty("answers")[0].GetProperty("name").ValueKind)
            .IsEqualTo(JsonValueKind.Null);
        UpstreamRequestCapture.CapturedUpstreamRequest upstream = capture.One(MockEndpointMap.DecisionsPath);
        await Assert.That(upstream.Method).IsEqualTo("POST");
        await Assert.That(upstream.Header("Authorization")).StartsWith("Bearer ");
        using JsonDocument requestDoc = JsonDocument.Parse(upstream.Text);
        await Assert.That(requestDoc.RootElement.GetProperty("model").GetString()).IsEqualTo("mock.decisions");
        JsonElement questions = requestDoc.RootElement.GetProperty("questions");
        await Assert.That(questions[0].GetProperty("name").GetString()).IsEqualTo("q0");
        await Assert.That(questions[1].GetProperty("name").GetString()).IsEqualTo("keep");
    }

    [Test]
    public async Task NativePlaceholderNamesRestored(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog);
        const string request =
            """{"model":"mock-decisions","input":"x","questions":[{"type":"predicate","instructions":"q","name":"dup"},{"type":"predicate","instructions":"p","name":"dup"}]}""";
        const string upstream =
            """{"model":"mock.decisions","usage":{"input_tokens":1,"output_tokens":2},"answers":[{"type":"predicate","name":"dup","probability":0.5},{"type":"predicate","name":"q1","probability":0.25}]}""";
        app.Control.SetScript(MockEndpointMap.DecisionsPath, new MockScriptStep(Body: upstream));
        using HttpResponseMessage response = await PostAsync(app, request, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(await response.Content.ReadAsStringAsync(ct))
            .IsEqualTo(upstream.Replace("\"name\":\"q1\"", "\"name\":\"dup\"", StringComparison.Ordinal));
    }

    [Test]
    public async Task SystemOneModelTranslatesAndMapsResponse(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var capture = new UpstreamRequestCapture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock, modelsBody: Catalog, wrapPrimary: capture.Wrap);
        app.Control.SetScript(MockEndpointMap.SystemOnePath, new MockScriptStep(Body: TranslatedResponse));
        using HttpResponseMessage response = await PostAsync(app, RequestJson("mock-systemone"), ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(await response.Content.ReadAsStringAsync(ct))
            .IsEqualTo("""{"answers":[{"type":"predicate","name":null,"probability":0.75}],"model":"mock.systemone","usage":{"input_tokens":3,"input_tokens_details":{"cached_tokens":0,"cache_write_tokens":0},"output_tokens":4,"output_tokens_details":{"reasoning_tokens":0},"total_tokens":7}}""");
        await Assert.That(capture.One(MockEndpointMap.SystemOnePath).Text)
            .IsEqualTo("""{"model":"mock.systemone","state":"x","questions":{"q0":{"type":"noul","instructions":"q"}}}""");
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.DecisionsPath)).IsEqualTo(0);
    }

    [Test]
    public async Task UnsupportedEndpointMessage(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog);
        using HttpResponseMessage response = await PostAsync(app, RequestJson("mock-neither"), ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        JsonElement error = document.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("message").GetString())
            .IsEqualTo("The selected model does not support the decisions endpoint.");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
        await Assert.That(error.GetProperty("param").GetString()).IsEqualTo("model");
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.DecisionsPath)).IsEqualTo(0);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.SystemOnePath)).IsEqualTo(0);
    }

    [Test]
    public async Task ValidationErrorContextAndDetails(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog);
        using HttpResponseMessage response = await PostAsync(
            app, """{"model":"","input":"x","questions":[]}""", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        JsonElement error = document.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("message").GetString()).IsEqualTo("Invalid request payload");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
        await Assert.That(error.GetProperty("param").GetString()).IsEqualTo("openai.decisions");
        JsonElement details = error.GetProperty("details");
        await Assert.That(details.GetArrayLength()).IsGreaterThanOrEqualTo(2);
        string[] messages = details.EnumerateArray().Select(static detail => detail.GetProperty("message").GetString()!).ToArray();
        await Assert.That(messages.Any(message => message.Contains("Too small", StringComparison.Ordinal))).IsTrue();
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.DecisionsPath)).IsEqualTo(0);
    }

    [Test]
    public async Task PolicyErrorCodeOnSystemOneOnly(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog);
        using HttpResponseMessage response = await PostAsync(
            app, RequestJson("mock-systemone", ",\"safety_identifier\":\"s\""), ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        JsonElement error = document.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("message").GetString())
            .IsEqualTo("safety_identifier is not supported by System One models.");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("translation_error");
        await Assert.That(error.GetProperty("code").GetString()).IsEqualTo("unsupported_decisions_safety_identifier");
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.SystemOnePath)).IsEqualTo(0);
    }

    [Test]
    public async Task NativeModelSkipsSystemOnePolicy(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var capture = new UpstreamRequestCapture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock, modelsBody: Catalog, wrapPrimary: capture.Wrap);
        app.Control.SetScript(MockEndpointMap.DecisionsPath, new MockScriptStep(Body: NativeResponse));
        const string request =
            """{"model":"mock-decisions","input":"x","questions":[{"type":"predicate","instructions":"q"},{"type":"predicate","instructions":"p","name":"keep"}],"safety_identifier":"s","prompt_cache_key":"k","prompt_cache_options":{"mode":"explicit","ttl":"30m"}}""";
        using HttpResponseMessage response = await PostAsync(app, request, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        string upstream = capture.One(MockEndpointMap.DecisionsPath).Text;
        await Assert.That(upstream).Contains("\"safety_identifier\":\"s\"", StringComparison.Ordinal);
        await Assert.That(upstream).Contains("\"prompt_cache_key\":\"k\"", StringComparison.Ordinal);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.SystemOnePath)).IsEqualTo(0);
    }

    [Test]
    public async Task UpstreamStructuredAndValidationErrorsNormalized(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock, modelsBody: Catalog, upstreamQueueMaxRetries: 0);
        app.Control.SetScript(MockEndpointMap.SystemOnePath,
            new MockScriptStep(
                Status: 400,
                Body: """{"error":{"message":"bad choice","type":"invalid_request_error","param":"questions.q0.criteria.c0","code":"invalid_choice"}}"""),
            new MockScriptStep(
                Status: 400,
                Body: """{"detail":[{"loc":["questions","q0","criteria","c0"],"msg":"bad choice","type":"bad_type","evidence":{"drop":true}},{"loc":["questions","q0"],"msg":"second","type":"bad_second"}]}"""));

        using (HttpResponseMessage structured = await PostAsync(app, RequestJson("mock-systemone"), ct: ct))
        {
            await Assert.That((int)structured.StatusCode).IsEqualTo(400);
            using JsonDocument document = JsonDocument.Parse(await structured.Content.ReadAsStringAsync(ct));
            JsonElement error = document.RootElement.GetProperty("error");
            await Assert.That(error.GetProperty("message").GetString()).IsEqualTo("bad choice");
            await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
            await Assert.That(error.GetProperty("param").GetString()).IsEqualTo("questions[0]");
            await Assert.That(error.GetProperty("code").GetString()).IsEqualTo("invalid_choice");
        }

        using (HttpResponseMessage validation = await PostAsync(app, RequestJson("mock-systemone"), ct: ct))
        {
            await Assert.That((int)validation.StatusCode).IsEqualTo(400);
            string text = await validation.Content.ReadAsStringAsync(ct);
            await Assert.That(text.Contains("evidence", StringComparison.Ordinal)).IsFalse();
            using JsonDocument document = JsonDocument.Parse(text);
            JsonElement error = document.RootElement.GetProperty("error");
            await Assert.That(error.GetProperty("code").GetString()).IsEqualTo("upstream_validation_error");
            await Assert.That(error.GetProperty("param").GetString()).IsEqualTo("questions[0]");
            JsonElement details = error.GetProperty("details");
            await Assert.That(details.GetArrayLength()).IsEqualTo(2);
            await Assert.That(details[0].GetProperty("path").GetString()).IsEqualTo("questions[0]");
            await Assert.That(details[0].GetProperty("message").GetString()).IsEqualTo("bad choice");
            await Assert.That(details[0].GetProperty("code").GetString()).IsEqualTo("bad_type");
        }
    }

    [Test]
    public async Task UpstreamErrorRetryAfterOnly(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock, modelsBody: Catalog, upstreamQueueMaxRetries: 0);
        app.Control.SetScript(MockEndpointMap.SystemOnePath, new MockScriptStep(
            Status: 400,
            Headers: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["x-request-id"] = "mock-correlation-0001",
                ["retry-after"] = "7",
                ["x-github-request-id"] = "must-not-copy",
                ["x-ratelimit-remaining"] = "5",
                ["x-ratelimit-limit"] = "10",
            },
            Body: """{"error":{"message":"bad","type":"invalid_request_error"}}"""));
        using HttpResponseMessage response = await PostAsync(
            app, RequestJson("mock-systemone"), callerRequestId: "caller-0014b", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        await Assert.That(Header(response, "retry-after")).IsEqualTo("7");
        await Assert.That(Header(response, "x-github-request-id")).IsNull();
        await Assert.That(Header(response, "x-ratelimit-remaining")).IsNull();
        await Assert.That(Header(response, "x-ratelimit-limit")).IsNull();
        await Assert.That(Header(response, "x-request-id")).IsEqualTo("caller-0014b");
    }

    [Test]
    public async Task UpstreamInvalidJsonReturns502(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog);
        app.Control.SetScript(MockEndpointMap.SystemOnePath, new MockScriptStep(Body: "not-json"));
        using HttpResponseMessage response = await PostAsync(app, RequestJson("mock-systemone"), ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(502);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        JsonElement error = document.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("message").GetString())
            .IsEqualTo("Upstream decisions response was not valid JSON.");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("translation_error");
        await Assert.That(error.GetProperty("code").GetString()).IsEqualTo("invalid_upstream_decisions_response");
    }

    [Test]
    public async Task UpstreamInvalidResponseReturns502(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog);
        app.Control.SetScript(MockEndpointMap.SystemOnePath, new MockScriptStep(
            Body: """{"model":"mock.systemone","answers":{"q0":{"type":"noul","noul":1.5}},"usage":{"input_tokens":1,"output_tokens":2}}"""));
        using HttpResponseMessage response = await PostAsync(app, RequestJson("mock-systemone"), ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(502);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        JsonElement error = document.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("message").GetString())
            .IsEqualTo("Upstream decisions response has an invalid shape.");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("translation_error");
        await Assert.That(error.GetProperty("code").GetString()).IsEqualTo("invalid_upstream_decisions_response");
    }

    [Test]
    public async Task SuccessCopiesDiagnosticHeaders(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog);
        app.Control.SetScript(MockEndpointMap.DecisionsPath, new MockScriptStep(
            Headers: Diagnostics(),
            Body: NativeResponse));
        using HttpResponseMessage response = await PostAsync(
            app, NativeRequest, callerRequestId: "caller-0014b", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(Header(response, "x-request-id")).IsEqualTo("caller-0014b");
        await Assert.That(Header(response, "retry-after")).IsEqualTo("5");
        await Assert.That(Header(response, "x-github-request-id")).IsEqualTo("gh-0014b");
        await Assert.That(Header(response, "x-ratelimit-remaining")).IsEqualTo("42");
        await Assert.That(Header(response, "x-ratelimit-limit")).IsEqualTo("100");
    }

    [Test]
    public async Task CapacityRetryReplays(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            jitter: static () => 0,
            modelsBody: Catalog);
        app.Control.SetScript(MockEndpointMap.DecisionsPath,
            Capacity(),
            new MockScriptStep(Body: NativeResponse));
        long checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> pending = PostAsync(app, NativeRequest, ct: ct);
        await AdvanceZeroRetriesAsync(clock, checkpoint, ct);
        using HttpResponseMessage response = await pending.WaitAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.DecisionsPath)).IsEqualTo(2);
    }

    [Test]
    public async Task TimeoutReturns504(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Catalog,
            upstreamTimeoutSeconds: 3);
        MockScriptGate gate = app.Control.ScriptGate("decisions-timeout");
        app.Control.SetScript(MockEndpointMap.DecisionsPath, new MockScriptStep(Gate: "decisions-timeout"));
        Task<HttpResponseMessage> pending = PostAsync(app, NativeRequest, ct: ct);
        try
        {
            await gate.Entered.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(3));
            using HttpResponseMessage response = await pending.WaitAsync(ct);
            await ErrorAsync(response, 504, "timeout_error", TimeoutMessage, ct);
            await gate.Cancelled.WaitAsync(ct);
            await Assert.That(app.Control.GetPathCount(MockEndpointMap.DecisionsPath)).IsEqualTo(1);
        }
        finally
        {
            gate.Release();
        }
    }

    [Test]
    public async Task ClientAbortReleasesUpstream(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog);
        MockScriptGate gate = app.Control.ScriptGate("decisions-abort");
        app.Control.SetScript(MockEndpointMap.DecisionsPath, new MockScriptStep(Gate: "decisions-abort"));
        using var client = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task<HttpResponseMessage> pending = PostAsync(app, NativeRequest, ct: client.Token);
        try
        {
            await gate.Entered.WaitAsync(ct);
            await client.CancelAsync();
            try
            {
                using HttpResponseMessage response = await pending.WaitAsync(ct);
                _ = response;
            }
            catch (Exception error) when (error is OperationCanceledException or HttpRequestException or IOException)
            {
            }

            await gate.Cancelled.WaitAsync(ct);
            ObservedRequest recent = await WaitForRecentAsync(app, ct);
            await Assert.That(recent.State).IsEqualTo(ObservedRequestState.Aborted);
            await Assert.That(app.Control.GetPathCount(MockEndpointMap.DecisionsPath)).IsEqualTo(1);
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
        app.Control.SetScript(MockEndpointMap.DecisionsPath, new MockScriptStep(Body: NativeResponse));
        using HttpResponseMessage allowed = await PostAsync(app, NativeRequest, ct: ct);
        await Assert.That((int)allowed.StatusCode).IsEqualTo(200);
        using HttpResponseMessage limited = await PostAsync(app, NativeRequest, ct: ct);
        await ErrorAsync(limited, 429, "rate_limit_error", "Rate limit exceeded", ct);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.DecisionsPath)).IsEqualTo(1);
    }

    [Test]
    public async Task RequestActivityRecordsModelAndEffects(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog);
        app.Control.SetScript(MockEndpointMap.DecisionsPath, new MockScriptStep(Body: NativeResponse));
        using HttpResponseMessage response = await PostAsync(app, NativeRequest, path: "/v1/decisions", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        ObservedRequest recent = await WaitForRecentAsync(app, ct);
        await Assert.That(recent.Endpoint).IsEqualTo("/v1/decisions");
        await Assert.That(recent.RequestedModel).IsEqualTo("mock-decisions");
        await Assert.That(recent.EffectiveModel).IsEqualTo("mock.decisions");
        await Assert.That(recent.Effects.Any(effect => effect.Id == "model.auto_correct" && effect.Count == 1)).IsTrue();
    }

    [Test]
    public async Task BodyCapRejectsOver32Mb(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog);
        byte[] small = Encoding.UTF8.GetBytes(NativeRequest);
        var content = new ByteArrayContent(small);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        content.Headers.ContentLength = RequestLimits.JsonBytes + 1L;
        using var request = new HttpRequestMessage(HttpMethod.Post, "/decisions") { Content = content };
        using HttpResponseMessage response = await app.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(413);
        await Assert.That(await response.Content.ReadAsStringAsync(ct))
            .IsEqualTo("""{"error":{"message":"Request body too large.","type":"invalid_request_error"}}""");
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.DecisionsPath)).IsEqualTo(0);
    }
}
