using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.MockUpstream;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

public sealed class UpstreamRecoveryRouteTests
{
    private static readonly string[] TerminalDialects = ["chat", "messages", "responses"];
    private static readonly int[] TerminalStatuses = [429, 529];
    private static readonly string[] TerminalJitterLabels = ["low", "mid", "high"];
    private static readonly int[] TerminalRetryCounts = [0, 1];

    public static IEnumerable<(string Dialect, int Status, string Random, int Retries)> TerminalRows() =>
        from dialect in TerminalDialects
        from status in TerminalStatuses
        from random in TerminalJitterLabels
        from retries in TerminalRetryCounts
        where dialect != "responses" || retries == 1
        select (dialect, status, random, retries);

    [Test, MethodDataSource(nameof(TerminalRows)), Timeout(10_000)]
    public async Task TerminalCapacityMatchesPinnedOracle(string dialect, int status, string random, int retries, CancellationToken ct)
    {
        string name = $"{dialect}-upstream-{status}-{random}-r{retries}";
        string directory = Path.Combine(HostFixture.RepoRoot(), "tests", "Ghcp.HostTests", "Fixtures", "UpstreamRecovery", "Route");
        using JsonDocument meta = ReadFixture(directory, name, "meta");
        using JsonDocument request = ReadFixture(directory, name, "request");
        using JsonDocument upstream = ReadFixture(directory, name, "upstream");
        using JsonDocument oracle = ReadFixture(directory, name, "oracle");
        using JsonDocument expected = ReadFixture(directory, name, "expected");
        JsonElement config = meta.RootElement;
        var clock = new ObservingFakeTimeProvider(config.GetProperty("startTime").GetDateTimeOffset());
        double jitter = config.GetProperty("random").GetDouble();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock, jitter: () => jitter, upstreamQueueMaxRetries: config.GetProperty("maxRetries").GetInt32());
        JsonElement sent = request.RootElement;
        JsonElement step = upstream.RootElement;
        Dictionary<string, string> headers = HeaderMap(step);
        headers["content-type"] = step.GetProperty("contentType").GetString()!;
        string path = WirePath(sent.GetProperty("path").GetString()!);
        app.Control.SetScript(path, Enumerable.Repeat(
            new MockScriptStep(step.GetProperty("status").GetInt32(), headers, step.GetProperty("body").GetString()), retries + 1).ToArray());

        long checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> pending = SendAsync(app, new HttpMethod(sent.GetProperty("method").GetString()!),
            sent.GetProperty("path").GetString()!, sent.GetProperty("body").GetString(), ct, HeaderMap(sent));
        int delay = (int)Math.Floor(2000 * jitter);
        if (retries == 1)
        {
            await clock.WaitForTimerAsync(TimeSpan.FromMilliseconds(delay), checkpoint).WaitAsync(ct);
            clock.Advance(TimeSpan.FromMilliseconds(config.GetProperty("advanceMs").GetInt32()));
        }

        using HttpResponseMessage response = await pending.WaitAsync(ct);
        string actual = await response.Content.ReadAsStringAsync(ct);
        JsonElement expectedResult = expected.RootElement;
        JsonElement oracleResult = oracle.RootElement;
        await Assert.That((int)response.StatusCode).IsEqualTo(expectedResult.GetProperty("status").GetInt32());
        await Assert.That((int)response.StatusCode).IsEqualTo(oracleResult.GetProperty("status").GetInt32());
        await Assert.That(actual).IsEqualTo(expectedResult.GetProperty("body").GetString());
        await Assert.That(actual).IsEqualTo(oracleResult.GetProperty("body").GetString());
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo(expectedResult.GetProperty("contentType").GetString());
        foreach ((string header, string value) in HeaderMap(expectedResult))
        {
            if (string.Equals(header, "x-request-id", StringComparison.OrdinalIgnoreCase))
            {
                string? caller = HeaderMap(sent).FirstOrDefault(
                    pair => string.Equals(pair.Key, "x-request-id", StringComparison.OrdinalIgnoreCase)).Value;
                string? actualCorrelation = Header(response, header);
                await Assert.That(actualCorrelation).IsNotNull().Because("x-request-id");
                if (!string.IsNullOrEmpty(caller))
                {
                    await Assert.That(actualCorrelation).IsEqualTo(caller).Because("x-request-id caller");
                }
                else
                {
                    await Assert.That(Guid.TryParse(actualCorrelation, out _)).IsTrue()
                        .Because($"x-request-id uuid {actualCorrelation}");
                }

                await Assert.That(actualCorrelation).IsNotEqualTo(value).Because("upstream x-request-id leaked");
                continue;
            }

            await Assert.That(Header(response, header)).IsEqualTo(value).Because(header);
        }

        await Assert.That(Header(response, "retry-after")).IsEqualTo(HeaderMap(oracleResult)["retry-after"]);
        await Assert.That(app.Control.GetPathCount(path)).IsEqualTo(expectedResult.GetProperty("upstreamCalls").GetInt32());
    }

    [Test, Timeout(10_000)]
    [Arguments(429, "7", "7")]
    [Arguments(529, "2.5", "2.5")]
    [Arguments(529, "Fri, 18 Dec 2026 00:00:10 GMT", "Fri, 18 Dec 2026 00:00:10 GMT")]
    [Arguments(429, "soon", "1")]
    [Arguments(529, "-1", "1")]
    [Arguments(529, null, "1")]
    public async Task CapacityKeepsValidHeaderAndReplacesInvalidHeader(int status, string? header, string expected, CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock(), jitter: static () => 0.5001, upstreamQueueMaxRetries: 0);
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(status, retryAfter: header));
        using HttpResponseMessage response = await PostAsync(app, ChatPath, ct);
        await ErrorAsync(response, status, CapacityType(status), "source busy", ct, retryAfter: expected);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task RetryAfterDateIsMeasuredAgainstUpstreamDateInsteadOfWallClock(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, jitter: static () => 0,
            upstreamQueueMaxDelaySeconds: 1, modelsBody: Catalog);
        Dictionary<string, string> headers = Headers("Retry-After", "Fri, 18 Dec 2026 00:00:03 GMT");
        headers["Date"] = "Fri, 18 Dec 2026 00:00:00 GMT";
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(429) with { Headers = headers }, new MockScriptStep());
        long checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> pending = PostAsync(app, ChatPath, ct);
        await clock.WaitForTimerAsync(TimeSpan.FromSeconds(3), checkpoint).WaitAsync(ct);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(1);
        clock.Advance(TimeSpan.FromSeconds(3));
        using HttpResponseMessage response = await pending.WaitAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(2);
    }

    public static IEnumerable<(string Method, string Route, int Status, bool Replays)> RetryClasses()
    {
        foreach (int status in new[] { 408, 429, 500, 502, 503, 504, 529 })
        {
            yield return ("POST", ChatPath, status, status is 429 or 529);
            yield return ("GET", "/v1/responses/resp_matrix", status, true);
            yield return ("DELETE", "/v1/responses/resp_matrix", status, false);
        }

        yield return ("POST", MessagesPath, 529, true);
        yield return ("POST", MessagesPath, 500, false);
        yield return ("POST", ResponsesPath, 429, true);
        yield return ("POST", ResponsesPath, 502, false);
        yield return ("GET", "/v1/responses/resp_matrix/input_items", 502, true);
        yield return ("POST", "/v1/responses/input_tokens", 503, true);
        yield return ("GET", "/v1/models", 504, true);
    }

    [Test, MethodDataSource(nameof(RetryClasses)), Timeout(10_000)]
    public async Task RouteDeclaresCorrectRetryClass(string method, string path, int initial, bool replays, CancellationToken ct)
    {
        bool catalog = path == "/v1/models";
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, jitter: static () => 0,
            modelsBody: catalog ? """{"data":[]}""" : Catalog);
        string upstream = path == MessagesPath ? MockEndpointMap.MessagesPath : path[3..];
        string? body = method == "POST" ? path == "/v1/responses/input_tokens" ? Responses() : BodyFor(path) : null;
        if (catalog)
        {
            app.Control.SetModelsBody(Catalog);
        }

        app.Control.ResetPathCounts();
        app.Control.SetScript(upstream, Capacity(initial), new MockScriptStep());
        long checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> pending = SendAsync(app, new HttpMethod(method), path, body, ct);
        if (replays)
        {
            await AdvanceZeroRetriesAsync(clock, checkpoint, ct);
        }

        using HttpResponseMessage response = await pending.WaitAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(replays ? 200 : initial);
        await Assert.That(app.Control.GetPathCount(upstream)).IsEqualTo(replays ? 2 : 1);
    }

    [Test, Timeout(10_000)]
    public async Task TwoRetriesReuseEncodedBytesRequestIdAndBearer(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        using var capture = new Capture();
        var bearers = new ConcurrentQueue<string?>();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, jitter: static () => 0,
            upstreamQueueMaxRetries: 2, captureDirectory: capture.DirectoryPath, modelsBody: Catalog,
            wrapPrimary: inner => new InspectingHandler(inner, request =>
            {
                if (request.RequestUri?.AbsolutePath == MockEndpointMap.ChatPath)
                {
                    bearers.Enqueue(request.Headers.Authorization?.Parameter);
                }
            }));
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(429), Capacity(), Capacity(message: "last refusal"));
        long checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> pending = PostAsync(app, ChatPath, ct, Chat("gpt-4-1", ",\"max_tokens\":123"));
        await AdvanceZeroRetriesAsync(clock, checkpoint, ct, retries: 2);
        using HttpResponseMessage response = await pending.WaitAsync(ct);
        await ErrorAsync(response, 529, "overloaded_error", "last refusal", ct, retryAfter: "0");
        List<Call> calls = capture.At(MockEndpointMap.ChatPath);
        await Assert.That(calls.Count).IsEqualTo(3);
        await Assert.That(calls[0].Hash).IsEqualTo(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(calls[0].Body))));
        await Assert.That(Guid.TryParse(calls[0].RequestId, out _)).IsTrue();
        await Assert.That(calls).IsEquivalentTo(Enumerable.Repeat(calls[0], 3));
        await Assert.That(bearers.Count).IsEqualTo(3);
        await Assert.That(bearers.All(bearer => bearer == MockCredentials.FormatCopilotBearer(1))).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task UnauthorizedReturnsTheSlotDuringRefreshAndDoesNotSpendRetry(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        using var capture = new Capture();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, jitter: static () => 0,
            upstreamQueueConcurrency: 1, captureDirectory: capture.DirectoryPath, modelsBody: Catalog);
        MockScriptGate refresh = app.Control.ScriptGate("token-refresh");
        app.Control.SetScript(MockEndpointMap.TokenPath, new MockScriptStep(Gate: "token-refresh"));
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(401), Capacity(429), new MockScriptStep());
        long checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> pending = PostAsync(app, ChatPath, ct);
        try
        {
            await refresh.Entered.WaitAsync(ct);
            using HttpResponseMessage other = await PostAsync(app, MessagesPath, ct);
            await Assert.That((int)other.StatusCode).IsEqualTo(200);
            await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(1);
        }
        finally
        {
            refresh.Release();
        }

        await AdvanceZeroRetriesAsync(clock, checkpoint, ct);
        using HttpResponseMessage response = await pending.WaitAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.TokenPath)).IsEqualTo(2);
        List<Call> calls = capture.At(MockEndpointMap.ChatPath);
        await Assert.That(calls.Count).IsEqualTo(3);
        await Assert.That(calls[1].RequestId).IsNotEqualTo(calls[0].RequestId);
        await Assert.That(calls[2].RequestId).IsEqualTo(calls[1].RequestId);
        await Assert.That(calls[2].Hash).IsEqualTo(calls[0].Hash);
    }

    [Test, Timeout(10_000)]
    [Arguments(429)]
    [Arguments(529)]
    public async Task LongServerCooldownIsKeptAndRemainingCooldownRoundsUp(int status, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, jitter: static () => 0,
            upstreamRecoveryBudgetSeconds: 5, upstreamQueueMaxDelaySeconds: 2, modelsBody: Catalog);
        app.Control.SetScript(MockEndpointMap.ChatPath, Capacity(status, retryAfter: "30"));
        using HttpResponseMessage initial = await PostAsync(app, ChatPath, ct);
        await ErrorAsync(initial, status, CapacityType(status), "source busy", ct, retryAfter: "30");
        clock.Advance(TimeSpan.FromMilliseconds(1234));

        string route = status == 429 ? MessagesPath : ChatPath;
        using HttpResponseMessage followup = await PostAsync(app, route, ct);
        await ErrorAsync(followup, status, CapacityType(status), LocalCapacityMessage(status), ct,
            anthropic: route == MessagesPath, retryAfter: "29");
        await Assert.That(app.Control.GetPathCount(WirePath(route))).IsEqualTo(route == ChatPath ? 1 : 0);
    }

    [Test, Timeout(10_000)]
    [Arguments(429)]
    [Arguments(529)]
    [Arguments(0)]
    public async Task RetryFetchCannotOutliveRecoveryBudget(int initial, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        int attempts = 0;
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, jitter: static () => 0.5,
            upstreamRecoveryBudgetSeconds: 3, modelsBody: Catalog, wrapPrimary: inner => new InspectingHandler(inner, request =>
            {
                if (request.RequestUri?.AbsolutePath == MockEndpointMap.ChatPath)
                {
                    Interlocked.Increment(ref attempts);
                }
            }));
        MockScriptGate first = app.Control.ScriptGate("initial-fetch");
        MockScriptGate retry = app.Control.ScriptGate("stalled-retry");
        app.Control.SetScript(MockEndpointMap.ChatPath,
            initial == 0 ? new MockScriptStep(Refuse: true) : Capacity(initial, retryAfter: null) with { Gate = "initial-fetch" },
            new MockScriptStep(Gate: "stalled-retry"));
        long checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> pending = PostAsync(app, ChatPath, ct);
        try
        {
            if (initial != 0)
            {
                await first.Entered.WaitAsync(ct);
                clock.Advance(TimeSpan.FromSeconds(5));
                first.Release();
            }

            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(1), checkpoint).WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(1));
            await retry.Entered.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(2));
            using HttpResponseMessage response = await pending.WaitAsync(ct);
            if (initial == 0)
            {
                await ErrorAsync(response, 500, "error", "Connection refused (mock)", ct);
            }
            else
            {
                await ErrorAsync(response, initial, CapacityType(initial), LocalCapacityMessage(initial), ct, retryAfter: "1");
            }

            await retry.Cancelled.WaitAsync(ct);
            await Assert.That(attempts).IsEqualTo(2);
        }
        finally
        {
            first.Release();
            retry.Release();
        }
    }

    [Test, Timeout(10_000)]
    public async Task RefusalAndCapacitySpendTheSameRetry(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        int attempts = 0;
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, jitter: static () => 0,
            wrapPrimary: inner => new InspectingHandler(inner, request =>
            {
                if (request.RequestUri?.AbsolutePath == MockEndpointMap.ChatPath)
                {
                    Interlocked.Increment(ref attempts);
                }
            }));
        app.Control.SetScript(MockEndpointMap.ChatPath, new MockScriptStep(Refuse: true), Capacity(429), new MockScriptStep());
        long checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> pending = PostAsync(app, ChatPath, ct);
        await AdvanceZeroRetriesAsync(clock, checkpoint, ct);
        using HttpResponseMessage response = await pending.WaitAsync(ct);
        await ErrorAsync(response, 429, "rate_limit_error", "source busy", ct, retryAfter: "0");
        await Assert.That(attempts).IsEqualTo(2);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    [Arguments(ChatPath)]
    [Arguments(MessagesPath)]
    public async Task FullQueueIsRejectedBeforeAnyUpstreamCall(string route, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var full = new AdmissionSignal(static e => e.Kind == AdmissionEventKind.Queued && e.Pending == 2);
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, modelsBody: Catalog,
            configureBuilder: builder => builder.Services.AddSingleton(_ => new UpstreamAdmissionQueue(clock, 1, 2, full)));
        MockScriptGate gate = app.Control.ScriptGate("held-slot");
        app.Control.SetScript(MockEndpointMap.ResponsesPath, new MockScriptStep(Gate: "held-slot"));
        Task<HttpResponseMessage> holder = PostAsync(app, ResponsesPath, ct);
        Task<HttpResponseMessage>[] waiters;
        try
        {
            await gate.Entered.WaitAsync(ct);
            waiters = [PostAsync(app, ChatPath, ct), PostAsync(app, MessagesPath, ct)];
            await full.Event.WaitAsync(ct);
            using HttpResponseMessage response = await PostAsync(app, route, ct);
            await ErrorAsync(response, 503, "overloaded_error", "Upstream queue full", ct, anthropic: route == MessagesPath);
            await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(0);
            await Assert.That(app.Control.GetPathCount(MockEndpointMap.MessagesPath)).IsEqualTo(0);
        }
        finally
        {
            gate.Release();
        }

        using HttpResponseMessage active = await holder.WaitAsync(ct);
        await Assert.That((int)active.StatusCode).IsEqualTo(200);
        foreach (Task<HttpResponseMessage> waiter in waiters)
        {
            using HttpResponseMessage response = await waiter.WaitAsync(ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
        }

        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(1);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.MessagesPath)).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task RetryLogsExactDecisionAndUsesHttpControlledFifo(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        using var capture = new Capture();
        using var logs = new CapturingLoggerProvider();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, jitter: static () => 0.5,
            captureDirectory: capture.DirectoryPath, modelsBody: Catalog,
            configureBuilder: builder => builder.Logging.AddProvider(logs));
        await app.ControlAsync("""
            {"scripts":{"/chat/completions":[{"status":429,"body":{"error":{"message":"wait"}}},{"status":200,"gate":"released-by-control"}]}}
            """);
        MockScriptGate gate = app.Control.ScriptGate("released-by-control");
        long checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> pending = PostAsync(app, ChatPath, ct);
        try
        {
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(1), checkpoint).WaitAsync(ct);
            CapturingLoggerProvider.LogRecord warning = logs.Records.Single(static row => row.EventId.Name == "UpstreamRetry");
            await Assert.That(warning.Level).IsEqualTo(LogLevel.Warning);
            await Assert.That((string?)warning.State["Status"]).IsEqualTo("rate limited (429)");
            await Assert.That((string?)warning.State["Method"]).IsEqualTo("POST");
            await Assert.That((string?)warning.State["Path"]).IsEqualTo(MockEndpointMap.ChatPath);
            await Assert.That((string?)warning.State["Duration"]).IsEqualTo("1s");
            await Assert.That((int)warning.State["Attempt"]!).IsEqualTo(1);
            await Assert.That((int)warning.State["Limit"]!).IsEqualTo(1);
            await Assert.That(warning.Message).IsEqualTo("Upstream rate limited (429); retrying POST /chat/completions in 1s (attempt 1/1)");
            clock.Advance(TimeSpan.FromSeconds(1));
            await gate.Entered.WaitAsync(ct);
            await app.ControlAsync("""{"releaseGates":["released-by-control"]}""");
            using HttpResponseMessage response = await pending.WaitAsync(ct);
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            List<Call> calls = capture.At(MockEndpointMap.ChatPath);
            await Assert.That(calls.Count).IsEqualTo(2);
            await Assert.That(calls[1]).IsEqualTo(calls[0]);
        }
        finally
        {
            gate.Release();
        }
    }

    [Test, Timeout(10_000)]
    public async Task StreamTransportFailureBeforeFirstEventCannotReplayOrFallback(CancellationToken ct)
    {
        int attempts = 0;
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock(), jitter: static () => 0,
            modelsBody: Catalog, overloadFallbacks: Fallback(), wrapPrimary: inner =>
            {
                var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return new DelegateHttpHandler((request, token) =>
                {
                    if (request.RequestUri?.AbsolutePath != MockEndpointMap.ChatPath)
                    {
                        return invoker.SendAsync(request, token);
                    }

                    Interlocked.Increment(ref attempts);
                    var content = new StreamContent(new ThrowingRequestBodyStream(new IOException("mock stream reset after headers")));
                    content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/event-stream");
                    return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = content });
                });
            });
        using HttpResponseMessage response = await PostAsync(app, ChatPath, ct, Chat(extra: ",\"stream\":true"));
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(await response.Content.ReadAsStringAsync(ct)).IsEqualTo(string.Empty);
        await Assert.That(attempts).IsEqualTo(1);
    }

    private static JsonDocument ReadFixture(string directory, string name, string suffix) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, $"{name}.{suffix}.json")));
}
