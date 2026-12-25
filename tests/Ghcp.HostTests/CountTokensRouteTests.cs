using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

/// <summary>
/// `POST /v1/messages/count_tokens` end to end: the count, the three 404 shapes, the guard order (a syntax
/// failure spends no slot and prompts nobody), and the precedence of a translation 400 over an unknown
/// model 400. The expected number is the committed ghc-proxy oracle for the same body; the count does not
/// depend on the model id beyond its family and encoding, so the fixture's claude-sonnet-5.5 row and this
/// catalog's claude-opus-5.5 count identically.
/// </summary>
public sealed class CountTokensRouteTests
{
    private const string Route = "/v1/messages/count_tokens";
    private const string Prompt = "Accept incoming request? (Y/n)";

    private const string FixtureCase = "probe-claude-enum-tool";

    private static readonly string Fixture = Path.Combine(
        HostFixture.RepoRoot(),
        "tests",
        "Ghcp.CodecTests",
        "Fixtures",
        "MessagesCountTokens");

    private static string CountBody(string model = "claude-opus-5.5", string extra = "")
    {
        using JsonDocument template = JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixture, FixtureCase + ".in.json")));
        var body = new StringBuilder("{\"model\":\"").Append(model).Append("\",\"max_tokens\":256");
        body.Append(",\"system\":").Append(template.RootElement.GetProperty("system").GetRawText());
        body.Append(",\"messages\":").Append(template.RootElement.GetProperty("messages").GetRawText());
        body.Append(",\"tools\":").Append(template.RootElement.GetProperty("tools").GetRawText());
        body.Append(extra).Append('}');
        return body.ToString();
    }

    private static long Oracle()
    {
        using JsonDocument oracle = JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixture, FixtureCase + ".oracle.json")));
        return oracle.RootElement.GetProperty("input_tokens").GetInt64();
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string body, CancellationToken ct)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("application/json");
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct) =>
        JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));

    private static async Task AssertOpenAiNotFoundAsync(HttpResponseMessage response, string label, CancellationToken ct)
    {
        await Assert.That((int)response.StatusCode).IsEqualTo(404).Because(label);
        using JsonDocument body = await ReadJsonAsync(response, ct);
        await Assert.That(body.RootElement.TryGetProperty("type", out _)).IsFalse().Because(label);
        await Assert.That(body.RootElement.GetProperty("error").GetProperty("type").GetString())
            .IsEqualTo("not_found_error").Because(label);
        await Assert.That(body.RootElement.GetProperty("error").GetProperty("message").GetString())
            .IsEqualTo("Unknown endpoint. Check the request path.").Because(label);
    }

    [Test, Timeout(10_000)]
    public async Task AnswersTheOracleNumber(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(modelsBody: Catalog);
        app.Control.ResetPathCounts();
        using HttpResponseMessage response = await PostAsync(app.Client, Route, CountBody(), ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("application/json");
        using JsonDocument body = await ReadJsonAsync(response, ct);
        await Assert.That(body.RootElement.GetProperty("input_tokens").GetInt64()).IsEqualTo(Oracle());
        await Assert.That(body.RootElement.EnumerateObject().Count()).IsEqualTo(1);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task TrailingSlashIsTheSameRoute(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(modelsBody: Catalog);
        using HttpResponseMessage response = await PostAsync(app.Client, Route + "/", CountBody(), ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        using JsonDocument body = await ReadJsonAsync(response, ct);
        await Assert.That(body.RootElement.GetProperty("input_tokens").GetInt64()).IsEqualTo(Oracle());
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CaseVariantAnswersTheOpenAiEnvelope(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(modelsBody: Catalog);
        using HttpResponseMessage response = await PostAsync(app.Client, "/V1/MESSAGES/COUNT_TOKENS", CountBody(), ct);
        await AssertOpenAiNotFoundAsync(response, "case variant", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DoubleSlashAnswersTheOpenAiEnvelope(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(modelsBody: Catalog);
        using HttpResponseMessage response = await PostAsync(app.Client, Route + "//", CountBody(), ct);
        await AssertOpenAiNotFoundAsync(response, "double slash", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task GetOnTheExactPathAnswersTheAnthropicEnvelope(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(modelsBody: Catalog);
        using HttpResponseMessage response = await app.Client.GetAsync(Route, HttpCompletionOption.ResponseHeadersRead, ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(404);
        await Assert.That(response.Headers.Contains("allow")).IsFalse();
        using JsonDocument body = await ReadJsonAsync(response, ct);
        await Assert.That(body.RootElement.GetProperty("type").GetString()).IsEqualTo("error");
        await Assert.That(body.RootElement.GetProperty("error").GetProperty("type").GetString()).IsEqualTo("not_found_error");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnprefixedPathAnswersTheOpenAiEnvelope(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(modelsBody: Catalog);
        using HttpResponseMessage response = await PostAsync(app.Client, "/messages/count_tokens", CountBody(), ct);
        await AssertOpenAiNotFoundAsync(response, "unprefixed", ct);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CountsWithoutAnUpstreamRequest(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(modelsBody: Catalog);
        app.Control.ResetPathCounts();
        using HttpResponseMessage response = await PostAsync(app.Client, Route, CountBody(), ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(0);
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.MessagesPath)).IsEqualTo(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ServiceTierIsRejected(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(modelsBody: Catalog);
        using HttpResponseMessage response = await PostAsync(
            app.Client,
            Route,
            CountBody(extra: ",\"service_tier\":\"auto\""),
            ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        using JsonDocument body = await ReadJsonAsync(response, ct);
        JsonElement error = body.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("translation_error");
        await Assert.That(error.GetProperty("code").GetString()).IsEqualTo("unsupported_service_tier");
        await Assert.That(error.GetProperty("message").GetString())
            .IsEqualTo("Anthropic service_tier cannot be translated to Chat Completions.");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnknownModelIsRejected(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(modelsBody: Catalog);
        using HttpResponseMessage response = await PostAsync(app.Client, Route, CountBody("no-such-model-9"), ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        using JsonDocument body = await ReadJsonAsync(response, ct);
        JsonElement error = body.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
        await Assert.That(error.GetProperty("param").GetString()).IsEqualTo("model");
        await Assert.That(error.GetProperty("message").GetString()).IsEqualTo("The selected model could not be resolved.");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ValidationFailureCarriesTheCountParam(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(modelsBody: Catalog);
        using HttpResponseMessage response = await PostAsync(
            app.Client,
            Route,
            """{"model":"claude-opus-5.5","messages":[]}""",
            ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        using JsonDocument body = await ReadJsonAsync(response, ct);
        JsonElement error = body.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
        await Assert.That(error.GetProperty("param").GetString()).IsEqualTo("anthropic.messages.count_tokens");
        await Assert.That(error.GetProperty("message").GetString()).IsEqualTo("Invalid request payload");
        await Assert.That(error.GetProperty("details").GetArrayLength()).IsGreaterThan(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RateLimitAnswersWithoutRetryAfter(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: Clock(),
            rateLimitSeconds: 10,
            modelsBody: Catalog);
        using HttpResponseMessage first = await PostAsync(app.Client, Route, CountBody(), ct);
        await Assert.That((int)first.StatusCode).IsEqualTo(200);
        using HttpResponseMessage limited = await PostAsync(app.Client, Route, CountBody(), ct);

        await Assert.That((int)limited.StatusCode).IsEqualTo(429);
        await Assert.That(limited.Headers.Contains("retry-after")).IsFalse();
        using JsonDocument body = await ReadJsonAsync(limited, ct);
        JsonElement error = body.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("rate_limit_error");
        await Assert.That(error.GetProperty("message").GetString()).IsEqualTo("Rate limit exceeded");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ManualRejectionAnswers403AfterOnePrompt(CancellationToken ct)
    {
        var console = new RejectingConsole();
        await using TestApp app = await HostFixture.StartAsync(
            manual: true,
            modelsBody: Catalog,
            configureBuilder: builder => builder.Services.AddSingleton<IApprovalConsole>(console));
        app.Control.ResetPathCounts();
        using HttpResponseMessage response = await PostAsync(app.Client, Route, CountBody(), ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(403);
        using JsonDocument body = await ReadJsonAsync(response, ct);
        JsonElement error = body.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("forbidden");
        await Assert.That(error.GetProperty("message").GetString()).IsEqualTo("Request rejected");
        await Assert.That(console.Prompts.SequenceEqual([Prompt])).IsTrue();
        await Assert.That(app.Control.GetPathCount(MockEndpointMap.ChatPath)).IsEqualTo(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MalformedJsonSpendsNoSlotAndPromptsNothing(CancellationToken ct)
    {
        var console = new RejectingConsole();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: Clock(),
            rateLimitSeconds: 10,
            manual: true,
            modelsBody: Catalog,
            configureBuilder: builder => builder.Services.AddSingleton<IApprovalConsole>(console));
        using HttpResponseMessage malformed = await PostAsync(app.Client, Route, "{bad", ct);

        await Assert.That((int)malformed.StatusCode).IsEqualTo(400);
        using (JsonDocument body = await ReadJsonAsync(malformed, ct))
        {
            JsonElement error = body.RootElement.GetProperty("error");
            await Assert.That(error.GetProperty("message").GetString()).IsEqualTo("Bad Request");
            await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("invalid_request_error");
        }

        await Assert.That(console.Prompts).IsEmpty();

        // The slot the malformed body did not spend is still the first one: the next request is prompted.
        using HttpResponseMessage valid = await PostAsync(app.Client, Route, CountBody(), ct);
        await Assert.That((int)valid.StatusCode).IsEqualTo(403).Because("the approval console rejects");
        await Assert.That(console.Prompts.SequenceEqual([Prompt])).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task TranslationFailureBeatsUnknownModel(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(modelsBody: Catalog);
        using HttpResponseMessage response = await PostAsync(
            app.Client,
            Route,
            CountBody("no-such-model-9", extra: ",\"service_tier\":\"auto\""),
            ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        using JsonDocument body = await ReadJsonAsync(response, ct);
        JsonElement error = body.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("translation_error");
        await Assert.That(error.GetProperty("code").GetString()).IsEqualTo("unsupported_service_tier");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private sealed class RejectingConsole : IApprovalConsole, IApprovalPrompt
    {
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
            return ValueTask.FromResult(ApprovalInput.Key(ConsoleKey.N, 'n'));
        }

        public void Dispose()
        {
        }
    }
}
