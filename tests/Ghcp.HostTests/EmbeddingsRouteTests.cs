using System.IO.Pipelines;
using System.Net.Http.Headers;
using System.Text;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.RequestBody;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Http;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class EmbeddingsRouteTests
{
    private const string EmbeddingsJson =
        """{"object":"list","data":[{"object":"embedding","index":0,"embedding":[0.1,0.2]}],"model":"mock-embedding","usage":{"prompt_tokens":1,"total_tokens":1}}""";

    private static async Task<HttpResponseMessage> PostAsync(
        TestApp app,
        byte[] body,
        string? callerRequestId = null,
        CancellationToken ct = default)
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        var request = new HttpRequestMessage(HttpMethod.Post, "/embeddings") { Content = content };
        if (callerRequestId is not null)
        {
            request.Headers.TryAddWithoutValidation("x-request-id", callerRequestId);
        }

        return await app.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static Task<HttpResponseMessage> PostAsync(
        TestApp app,
        string body,
        string? callerRequestId = null,
        CancellationToken ct = default) =>
        PostAsync(app, Encoding.UTF8.GetBytes(body), callerRequestId, ct);

    private static async Task<string> BodyAsync(HttpResponseMessage response, CancellationToken ct) =>
        await response.Content.ReadAsStringAsync(ct);

    [Test]
    public async Task ForwardPathAuthAndModel(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var capture = new UpstreamRequestCapture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            wrapPrimary: capture.Wrap);
        using HttpResponseMessage response = await PostAsync(app, """{"input":"hello","model":"mock-embedding"}""", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(await BodyAsync(response, ct)).IsEqualTo(Encoding.UTF8.GetString(MockEndpointMap.EmbeddingsBody));
        UpstreamRequestCapture.CapturedUpstreamRequest upstream = capture.One(MockEndpointMap.EmbeddingsPath);
        await Assert.That(upstream.Method).IsEqualTo("POST");
        await Assert.That(upstream.Header("Authorization")).StartsWith("Bearer ");
        await Assert.That(upstream.Text).IsEqualTo("""{"input":["hello"],"model":"mock-embedding"}""");
    }

    [Test]
    public async Task StringInputNormalizesToArrayUpstream(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var capture = new UpstreamRequestCapture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            wrapPrimary: capture.Wrap);
        using HttpResponseMessage response = await PostAsync(app, """{"input":"alpha","model":"mock-embedding"}""", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(capture.One(MockEndpointMap.EmbeddingsPath).Text)
            .IsEqualTo("""{"input":["alpha"],"model":"mock-embedding"}""");
    }

    [Test]
    public async Task UnknownFieldsDimensionsPreserved(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var capture = new UpstreamRequestCapture();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            wrapPrimary: capture.Wrap);
        const string original =
            """{ "model":"mock-embedding", "input":["a","b"], "dimensions":8, "encoding_format":"base64", "user":"u-1", "extra":{"n":1e3,"ok":true} }""";
        using HttpResponseMessage response = await PostAsync(app, original, ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(capture.One(MockEndpointMap.EmbeddingsPath).Text).IsEqualTo(original);
    }

    [Test]
    public async Task EffectFreeReplaysTransientAndCapacity(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            jitter: static () => 0);
        app.Control.ResetPathCounts();
        app.Control.SetScript(MockEndpointMap.EmbeddingsPath,
            Capacity(500, retryAfter: "0"),
            new MockScriptStep(Body: EmbeddingsJson),
            Capacity(429, retryAfter: "0"),
            new MockScriptStep(Body: EmbeddingsJson));

        long checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> transient = PostAsync(app, """{"input":"x","model":"mock-embedding"}""", ct: ct);
        await AdvanceZeroRetriesAsync(clock, checkpoint, ct);
        using (HttpResponseMessage first = await transient.WaitAsync(ct))
        {
            await Assert.That((int)first.StatusCode).IsEqualTo(200);
        }

        checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> capacity = PostAsync(app, """{"input":"x","model":"mock-embedding"}""", ct: ct);
        await AdvanceZeroRetriesAsync(clock, checkpoint, ct);
        using (HttpResponseMessage second = await capacity.WaitAsync(ct))
        {
            await Assert.That((int)second.StatusCode).IsEqualTo(200);
        }

        await Assert.That(app.Control.GetPathCount(MockEndpointMap.EmbeddingsPath)).IsEqualTo(4);
    }

    [Test]
    public async Task UpstreamTimeoutMapsTo504(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            upstreamTimeoutSeconds: 3);
        MockScriptGate gate = app.Control.ScriptGate("embeddings-timeout");
        app.Control.SetScript(MockEndpointMap.EmbeddingsPath, new MockScriptStep(Gate: "embeddings-timeout"));
        Task<HttpResponseMessage> pending = PostAsync(app, """{"input":"x","model":"mock-embedding"}""", ct: ct);
        try
        {
            await gate.Entered.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(3));
            using HttpResponseMessage response = await pending.WaitAsync(ct);
            await ErrorAsync(response, 504, "timeout_error", TimeoutMessage, ct);
            await gate.Cancelled.WaitAsync(ct);
            await Assert.That(app.Control.GetPathCount(MockEndpointMap.EmbeddingsPath)).IsEqualTo(1);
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
            rateLimitSeconds: 30);
        using HttpResponseMessage allowed = await PostAsync(app, """{"input":"x","model":"mock-embedding"}""", ct: ct);
        await Assert.That((int)allowed.StatusCode).IsEqualTo(200);
        using HttpResponseMessage limited = await PostAsync(app, """{"input":"x","model":"mock-embedding"}""", ct: ct);
        await ErrorAsync(limited, 429, "rate_limit_error", "Rate limit exceeded", ct);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.EmbeddingsPath)).IsEqualTo(1);
    }

    [Test]
    public async Task SuccessDiagnosticsForwarded(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock);
        app.Control.SetScript(MockEndpointMap.EmbeddingsPath, new MockScriptStep(
            Headers: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["x-request-id"] = "mock-correlation-0001",
                ["retry-after"] = "5",
                ["x-github-request-id"] = "gh-0014a",
                ["x-ratelimit-remaining"] = "42",
                ["x-ratelimit-limit"] = "100",
            },
            Body: EmbeddingsJson));
        using HttpResponseMessage response = await PostAsync(
            app, """{"input":"hello","model":"mock-embedding"}""", callerRequestId: "caller-0014a", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(await BodyAsync(response, ct)).IsEqualTo(EmbeddingsJson);
        await Assert.That(response.Headers.GetValues("x-request-id").Single()).IsEqualTo("caller-0014a");
        await Assert.That(response.Headers.GetValues("retry-after").Single()).IsEqualTo("5");
        await Assert.That(response.Headers.GetValues("x-github-request-id").Single()).IsEqualTo("gh-0014a");
        await Assert.That(response.Headers.GetValues("x-ratelimit-remaining").Single()).IsEqualTo("42");
        await Assert.That(response.Headers.GetValues("x-ratelimit-limit").Single()).IsEqualTo("100");
        await Assert.That(response.Headers.GetValues("x-request-id").Single())
            .IsNotEqualTo("mock-correlation-0001");
    }

    [Test]
    public async Task ErrorDiagnosticsAndStatusCopied(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        const string upstreamError = """{"error":{"message":"slow down","type":"rate_limit_error"}}""";
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            upstreamQueueMaxRetries: 0);
        app.Control.SetScript(MockEndpointMap.EmbeddingsPath, new MockScriptStep(
            Status: 429,
            Headers: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["x-request-id"] = "mock-correlation-0001",
                ["retry-after"] = "9",
                ["x-github-request-id"] = "gh-err-0014a",
                ["x-ratelimit-remaining"] = "0",
                ["x-ratelimit-limit"] = "10",
            },
            Body: upstreamError));
        using HttpResponseMessage response = await PostAsync(
            app, """{"input":"hello","model":"mock-embedding"}""", callerRequestId: "caller-0014a", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(429);
        await Assert.That(await BodyAsync(response, ct)).IsEqualTo(upstreamError);
        await Assert.That(response.Headers.GetValues("x-request-id").Single()).IsEqualTo("caller-0014a");
        await Assert.That(response.Headers.GetValues("retry-after").Single()).IsEqualTo("9");
        await Assert.That(response.Headers.GetValues("x-github-request-id").Single()).IsEqualTo("gh-err-0014a");
        await Assert.That(response.Headers.GetValues("x-ratelimit-remaining").Single()).IsEqualTo("0");
        await Assert.That(response.Headers.GetValues("x-ratelimit-limit").Single()).IsEqualTo("10");
        await Assert.That(response.Headers.GetValues("x-request-id").Single())
            .IsNotEqualTo("mock-correlation-0001");
    }

    [Test]
    public async Task InvalidUpstreamJsonBecomesFiveHundred(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock);
        app.Control.SetScript(MockEndpointMap.EmbeddingsPath, new MockScriptStep(Body: "not-json"));
        using HttpResponseMessage response = await PostAsync(app, """{"input":"x","model":"mock-embedding"}""", ct: ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(500);
        await Assert.That(await BodyAsync(response, ct))
            .IsEqualTo("""{"error":{"message":"upstream response body is not valid JSON","type":"error"}}""");
    }

    [Test]
    public async Task RequestBodyCapRejectsOver32Mb(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock);
        byte[] small = """{"input":"x","model":"mock-embedding"}"""u8.ToArray();
        var content = new ByteArrayContent(small);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        content.Headers.ContentLength = RequestLimits.JsonBytes + 1L;
        using var request = new HttpRequestMessage(HttpMethod.Post, "/embeddings") { Content = content };
        using HttpResponseMessage response = await app.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(413);
        await Assert.That(await BodyAsync(response, ct))
            .IsEqualTo("""{"error":{"message":"Request body too large.","type":"invalid_request_error"}}""");
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.EmbeddingsPath)).IsEqualTo(0);

        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(new byte[32], ct);
        await pipe.Writer.CompleteAsync();
        try
        {
            BadHttpRequestException overflow = (await Assert.ThrowsAsync<BadHttpRequestException>(
                async () =>
                {
                    using RequestBufferLease lease = await RequestBufferLease.ReadAsync(pipe.Reader, maxBytes: 16, ct);
                    await Assert.That(lease.Memory.Length).IsEqualTo(32);
                }))!;
            await Assert.That(overflow.StatusCode).IsEqualTo(413);
            await Assert.That(overflow.Message).IsEqualTo(RequestLimits.TooLargeMessage);
            ProxyError? mapped = ProxyErrorMapping.Map(overflow);
            await Assert.That(mapped!.HttpStatus).IsEqualTo(413);
            await Assert.That(mapped.Message).IsEqualTo(RequestLimits.TooLargeMessage);
        }
        finally
        {
            await pipe.Reader.CompleteAsync();
        }
    }
}
