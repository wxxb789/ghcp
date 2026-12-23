using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

public sealed class RequestGuardRouteTests
{
    private const string Prompt = "Accept incoming request? (Y/n)";
    private static readonly ApprovalInput Approve = ApprovalInput.Key(ConsoleKey.Y, 'y');
    private static readonly ApprovalInput Reject = ApprovalInput.Key(ConsoleKey.N, 'n');

    [Test, Timeout(10_000)]
    [Arguments(ChatPath)]
    [Arguments(MessagesPath)]
    public async Task RateLimitRunsBeforeApprovalAndReopensAtExactBoundary(string route, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        var console = new RouteApprovalConsole(Reject, Approve);
        using var logs = new CapturingLoggerProvider();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, rateLimitSeconds: 10, manual: true,
            modelsBody: Catalog, configureBuilder: builder =>
            {
                builder.Services.AddSingleton<IApprovalConsole>(console);
                builder.Logging.AddProvider(logs);
            });
        bool anthropic = route == MessagesPath;
        using HttpResponseMessage denied = await PostAsync(app, route, ct);
        await ErrorAsync(denied, 403, "forbidden", "Request rejected", ct, anthropic);
        using HttpResponseMessage limited = await PostAsync(app, route, ct);
        await ErrorAsync(limited, 429, "rate_limit_error", "Rate limit exceeded", ct, anthropic);
        clock.Advance(TimeSpan.FromMilliseconds(9999));
        using HttpResponseMessage edge = await PostAsync(app, route, ct);
        await ErrorAsync(edge, 429, "rate_limit_error", "Rate limit exceeded", ct, anthropic);
        await Assert.That(console.Prompts.SequenceEqual([Prompt])).IsTrue();
        await Assert.That(app.Control.GetPathCount(WirePath(route))).IsEqualTo(0);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        using HttpResponseMessage reopened = await PostAsync(app, route, ct);
        await Assert.That((int)reopened.StatusCode).IsEqualTo(200);
        await Assert.That(console.Prompts.SequenceEqual([Prompt, Prompt])).IsTrue();
        await Assert.That(app.Control.GetPathCount(WirePath(route))).IsEqualTo(1);
        await WarningAsync(logs, "WarnRateLimitExceeded", [10, 1], static s => $"Rate limit exceeded. Need to wait {s} more seconds.");
    }

    [Test, Timeout(10_000)]
    [Arguments(ChatPath, "malformed")]
    [Arguments(MessagesPath, "malformed")]
    [Arguments(ResponsesPath, "malformed")]
    [Arguments("/v1/responses/input_tokens", "malformed")]
    [Arguments(ChatPath, "empty")]
    [Arguments(MessagesPath, "duplicate")]
    [Arguments(MessagesPath, "invalid-utf8")]
    public async Task SyntaxErrorsSkipGuardButSchemaErrorsSpendTheSlot(string route, string shape, CancellationToken ct)
    {
        var console = new RouteApprovalConsole(Approve);
        byte[] malformed = shape switch
        {
            "empty" => [],
            "duplicate" => """{"model":"claude-opus-5.5","model":"claude-opus-5.5","max_tokens":1,"messages":[]}"""u8.ToArray(),
            "invalid-utf8" => [.. "{\"model\":\""u8, 0xFF, .. "\"}"u8],
            _ => Encoding.UTF8.GetBytes("{bad"),
        };
        bool anthropic = route == MessagesPath;
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock(), rateLimitSeconds: 30, manual: true,
            modelsBody: Catalog, configureBuilder: builder => builder.Services.AddSingleton<IApprovalConsole>(console));
        using var message = new HttpRequestMessage(HttpMethod.Post, route) { Content = new ByteArrayContent(malformed) };
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using HttpResponseMessage syntax = await app.Client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
        await ErrorAsync(syntax, 400, "invalid_request_error", "Bad Request", ct, anthropic);
        await Assert.That(console.Prompts).IsEmpty();

        bool inputTokens = route == "/v1/responses/input_tokens";
        using HttpResponseMessage schema = await SendAsync(app, HttpMethod.Post, route, inputTokens ? "[]" : "{}", ct);
        await Assert.That((int)schema.StatusCode).IsEqualTo(400);
        await Assert.That(console.Prompts.SequenceEqual([Prompt])).IsTrue();
        string wire = inputTokens ? MockEndpointMap.ResponsesInputTokensPath : WirePath(route);
        string validBody = inputTokens ? Responses() : BodyFor(route);
        using HttpResponseMessage limited = await PostAsync(app, route, ct, validBody);
        await ErrorAsync(limited, 429, "rate_limit_error", "Rate limit exceeded", ct, anthropic);
        await Assert.That(console.Prompts.SequenceEqual([Prompt])).IsTrue();
        await Assert.That(app.Control.GetPathCount(wire)).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    [Arguments("GET", "/models")]
    [Arguments("GET", "/v1/models")]
    [Arguments("POST", "/responses")]
    [Arguments("POST", "/v1/responses")]
    [Arguments("POST", "/responses/input_tokens")]
    [Arguments("POST", "/v1/responses/input_tokens")]
    [Arguments("GET", "/responses/resp_guard")]
    [Arguments("GET", "/v1/responses/resp_guard/")]
    [Arguments("GET", "/responses/resp_guard/input_items")]
    [Arguments("GET", "/v1/responses/resp_guard/input_items/")]
    [Arguments("DELETE", "/responses/resp_guard")]
    [Arguments("DELETE", "/v1/responses/resp_guard/")]
    public async Task ModelsAndResponsesAliasesCannotBypassManualGuard(string method, string path, CancellationToken ct)
    {
        var console = new RouteApprovalConsole(Reject);
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock(), manual: true, modelsBody: Catalog,
            configureBuilder: builder => builder.Services.AddSingleton<IApprovalConsole>(console));
        app.Control.ResetPathCounts();
        using HttpResponseMessage response = await SendAsync(app, new HttpMethod(method), path, method == "POST" ? Responses() : null, ct);
        await ErrorAsync(response, 403, "forbidden", "Request rejected", ct);
        await Assert.That(console.Prompts.SequenceEqual([Prompt])).IsTrue();
        string wire = path.StartsWith("/v1/", StringComparison.Ordinal) ? path[3..] : path;
        await Assert.That(app.Control.GetPathCount(wire.TrimEnd('/'))).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    [Arguments("/health", 200)]
    [Arguments("/token", 200)]
    [Arguments("/usage", 200)]
    [Arguments("/unknown-guard-test", 404)]
    public async Task UnguardedRoutesIgnoreOccupiedSlotAndNeverPrompt(string path, int status, CancellationToken ct)
    {
        var console = new RouteApprovalConsole(Approve);
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock(), rateLimitSeconds: 30, manual: true,
            modelsBody: Catalog, configureBuilder: builder => builder.Services.AddSingleton<IApprovalConsole>(console));
        using HttpResponseMessage occupy = await PostAsync(app, ChatPath, ct);
        await Assert.That((int)occupy.StatusCode).IsEqualTo(200);
        using HttpResponseMessage response = await SendAsync(app, HttpMethod.Get, path, null, ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(status);
        await Assert.That(console.Prompts.SequenceEqual([Prompt])).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task WaitModeReservesSuccessiveSlotsAndLogsTheirSeconds(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        using var logs = new CapturingLoggerProvider();
        await using TestApp app = await HostFixture.StartAsync(timeProvider: clock, rateLimitSeconds: 10, wait: true,
            modelsBody: Catalog, configureBuilder: builder => builder.Logging.AddProvider(logs));
        using HttpResponseMessage first = await PostAsync(app, ChatPath, ct);
        await Assert.That((int)first.StatusCode).IsEqualTo(200);

        long checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> second = PostAsync(app, MessagesPath, ct);
        await clock.WaitForTimerAsync(TimeSpan.FromSeconds(10), checkpoint).WaitAsync(ct);
        checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> third = PostAsync(app, ResponsesPath, ct);
        await clock.WaitForTimerAsync(TimeSpan.FromSeconds(20), checkpoint).WaitAsync(ct);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.MessagesPath)).IsEqualTo(0);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ResponsesPath)).IsEqualTo(0);

        clock.Advance(TimeSpan.FromSeconds(10));
        using HttpResponseMessage slotTwo = await second.WaitAsync(ct);
        await Assert.That((int)slotTwo.StatusCode).IsEqualTo(200);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ResponsesPath)).IsEqualTo(0);
        clock.Advance(TimeSpan.FromSeconds(10));
        using HttpResponseMessage slotThree = await third.WaitAsync(ct);
        await Assert.That((int)slotThree.StatusCode).IsEqualTo(200);
        await WarningAsync(logs, "WarnRateLimitWait", [10, 20], static s => $"Rate limit reached. Waiting {s} seconds before proceeding...");
    }

    [Test, Timeout(10_000)]
    public async Task WaitWithoutAnIntervalDoesNotThrottle(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock(), rateLimitSeconds: 0, wait: true, modelsBody: Catalog);
        using HttpResponseMessage first = await PostAsync(app, ChatPath, ct);
        using HttpResponseMessage second = await PostAsync(app, ChatPath, ct);
        await Assert.That((int)first.StatusCode).IsEqualTo(200);
        await Assert.That((int)second.StatusCode).IsEqualTo(200);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(2);
    }

    private static async Task WarningAsync(CapturingLoggerProvider logs, string eventName, int[] seconds, Func<int, string> message)
    {
        CapturingLoggerProvider.LogRecord[] warnings = logs.Records.Where(r => r.EventId.Name == eventName).ToArray();
        await Assert.That(warnings.Length).IsEqualTo(seconds.Length);
        for (int index = 0; index < seconds.Length; index++)
        {
            CapturingLoggerProvider.LogRecord warning = warnings[index];
            await Assert.That(warning.Level).IsEqualTo(LogLevel.Warning);
            await Assert.That(Convert.ToInt32(warning.State["Seconds"], CultureInfo.InvariantCulture)).IsEqualTo(seconds[index]);
            await Assert.That(warning.Message).IsEqualTo(message(seconds[index]));
        }
    }

    private sealed class RouteApprovalConsole(params ApprovalInput[] inputs) : IApprovalConsole, IApprovalPrompt
    {
        private readonly Queue<ApprovalInput> _inputs = new(inputs);

        internal List<string> Prompts { get; } = [];

        public IApprovalPrompt OpenPrompt() => this;

        public bool Prompt(string text)
        {
            Prompts.Add(text);
            return true;
        }

        public ValueTask<ApprovalInput> ReadAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(_inputs.Dequeue());
        }

        public void Dispose() { }
    }
}
