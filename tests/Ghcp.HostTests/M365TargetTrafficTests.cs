using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.M365Target;
using Ghcp.Features.ModelCatalog;
using Ghcp.MockUpstream;
using Microsoft.Extensions.DependencyInjection;
using static Ghcp.HostTests.FakeM365Broker;

namespace Ghcp.HostTests;

public sealed class M365TargetTrafficTests
{
    private const string Claude = "claude-opus-5.5";
    private const string ResponsesOnly = "mock-responses-only";
    private const string MessagesRequest =
        """{"model":"claude-opus-5.5","max_tokens":64,"messages":[{"role":"user","content":"hi"}]}""";
    private const string ResponsesRequest = """{"model":"mock-responses-only","input":"hi"}""";

    private static readonly string[] ExcludedCopilotHeaders =
    [
        "editor-version",
        "editor-plugin-version",
        "user-agent",
        "copilot-integration-id",
        "x-github-api-version",
        "openai-intent",
        "x-vscode-user-agent-library-version",
        "x-request-id",
    ];

    private static string Catalog() => M365HostSupport.CatalogJson((Claude, ["/v1/messages"]), (ResponsesOnly, ["/responses"]));

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static async Task AssertGatewayHeadersAsync(M365HostSupport.M365CapturedRequest request)
    {
        Dictionary<string, string> headers = request.Headers;
        await Assert.That(headers.GetValueOrDefault("Authorization")).IsEqualTo("Bearer " + FakeToken);
        await Assert.That(headers.GetValueOrDefault("Content-Type")).IsEqualTo("application/json");
        await Assert.That(headers.GetValueOrDefault("anthropic-version")).IsEqualTo("2023-06-01");
        await Assert.That(headers.GetValueOrDefault("X-ClientType")).IsEqualTo("Copilot");
        await Assert.That(headers.GetValueOrDefault("X-ClientFeature")).IsEqualTo("LlmApiProxy");
        await Assert.That(headers.GetValueOrDefault("X-ClientScenario")).IsEqualTo("Code");
        await Assert.That(headers.GetValueOrDefault("X-HostPlatform")).IsEqualTo("Windows");
        await Assert.That(headers.GetValueOrDefault("X-Llm-Api-Version")).IsEqualTo("2026-10-16");
        await Assert.That(headers.GetValueOrDefault("X-Initiator")).IsEqualTo("user");
        await Assert.That(Guid.TryParse(headers.GetValueOrDefault("X-ConversationId"), out _)).IsTrue();
        await Assert.That(Guid.TryParse(headers.GetValueOrDefault("X-ClientCallId"), out _)).IsTrue();
        await Assert.That(headers["X-ConversationId"]).IsNotEqualTo(headers["X-ClientCallId"]);
        string[] expected =
        [
            "Authorization", "Content-Type", "anthropic-version", "X-ClientType", "X-ClientFeature",
            "X-ClientScenario", "X-HostPlatform", "X-Llm-Api-Version", "X-ConversationId", "X-ClientCallId",
            "X-Initiator",
        ];
        string[] extra = [.. headers.Keys
            .Where(name => !expected.Contains(name, StringComparer.OrdinalIgnoreCase))
            .Where(name => name is not ("Content-Length" or "Host"))
            .OrderBy(static name => name, StringComparer.Ordinal)];
        await Assert.That(extra).IsEmpty().Because(string.Join(",", extra));
        foreach (string excluded in ExcludedCopilotHeaders)
        {
            await Assert.That(headers.ContainsKey(excluded)).IsFalse().Because(excluded);
        }
    }

    private static M365HostSupport.M365CapturedRequest Upstream(
        List<M365HostSupport.M365CapturedRequest> captured, string path) =>
        captured.Last(request => request.Path == path);

    [Test, Timeout(10_000)]
    public async Task MessagesNativeSendsToSelectedEndpointWithM365Headers(CancellationToken ct)
    {
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async(
            [broker], Catalog(), wrapPrimary: M365HostSupport.Capture(captured));

        using HttpResponseMessage response = await M365HostSupport.PostJsonAsync(
            app.Client, "/v1/messages", MessagesRequest, ct);
        string body = await response.Content.ReadAsStringAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(body);
        M365HostSupport.M365CapturedRequest messages = Upstream(captured, "/api/v1/llmapi/v1/messages");
        await Assert.That(messages.Host).IsEqualTo("loki.delve.office.com");
        await AssertGatewayHeadersAsync(messages);
    }

    [Test, Timeout(10_000)]
    public async Task MessagesStreamPassesAnthropicSse(CancellationToken ct)
    {
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async(
            [broker], Catalog(), wrapPrimary: M365HostSupport.Capture(captured));

        using HttpResponseMessage response = await M365HostSupport.PostJsonAsync(
            app.Client,
            "/v1/messages",
            """{"model":"claude-opus-5.5","max_tokens":64,"stream":true,"messages":[{"role":"user","content":"hi"}]}""",
            ct);
        string body = await response.Content.ReadAsStringAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("text/event-stream");
        await Assert.That(body).Contains("event: message_start");
        await Assert.That(Upstream(captured, "/api/v1/llmapi/v1/messages")).IsNotNull();
    }

    [Test, Timeout(10_000)]
    public async Task MessagesNativeCatalogsMessagesCapability(CancellationToken ct)
    {
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async([broker], Catalog());
        AccountRuntime runtime = app.Services.GetRequiredService<AccountRuntimeTable>().DefaultRuntime;
        CopilotModel? model = runtime.Catalog.FindById(Claude);

        await Assert.That(model).IsNotNull();
        await Assert.That(model!.SupportedEndpoints).Contains("/v1/messages");
        await Assert.That(model.SupportedEndpoints).DoesNotContain("/responses");
        using HttpResponseMessage list = await app.Client.GetAsync("/v1/models", ct);
        string body = await list.Content.ReadAsStringAsync(ct);
        await Assert.That((int)list.StatusCode).IsEqualTo(200);
        await Assert.That(body).Contains(Claude);
        using HttpResponseMessage response = await M365HostSupport.PostJsonAsync(
            app.Client, "/v1/messages", MessagesRequest, ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
    }

    [Test, Timeout(10_000)]
    public async Task ResponsesClientGptSendsToSelectedEndpointWithM365Headers(CancellationToken ct)
    {
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async(
            [broker], Catalog(), wrapPrimary: M365HostSupport.Capture(captured));

        using HttpResponseMessage response = await M365HostSupport.PostJsonAsync(
            app.Client, "/responses", ResponsesRequest, ct);
        string body = await response.Content.ReadAsStringAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(body);
        M365HostSupport.M365CapturedRequest sent = Upstream(captured, "/api/v1/llmapi/responses");
        await Assert.That(sent.Host).IsEqualTo("loki.delve.office.com");
        await AssertGatewayHeadersAsync(sent);
    }

    [Test, Timeout(10_000)]
    public async Task ResponsesStreamPassesOpenAiSse(CancellationToken ct)
    {
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async(
            [broker], Catalog(), wrapPrimary: M365HostSupport.Capture(captured));

        using HttpResponseMessage response = await M365HostSupport.PostJsonAsync(
            app.Client,
            "/responses",
            """{"model":"mock-responses-only","input":"hi","stream":true}""",
            ct);
        string body = await response.Content.ReadAsStringAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("text/event-stream");
        await Assert.That(body).Contains("event: response.created");
        await Assert.That(Upstream(captured, "/api/v1/llmapi/responses")).IsNotNull();
    }

    [Test, Timeout(10_000)]
    public async Task MessagesClientOnGptTranslatesToResponses(CancellationToken ct)
    {
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async(
            [broker], Catalog(), wrapPrimary: M365HostSupport.Capture(captured));

        using HttpResponseMessage response = await M365HostSupport.PostJsonAsync(
            app.Client,
            "/v1/messages",
            """{"model":"mock-responses-only","max_tokens":64,"messages":[{"role":"user","content":"hi"}]}""",
            ct);
        string body = await response.Content.ReadAsStringAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(body);
        await Assert.That(captured.Any(request => request.Path == "/api/v1/llmapi/responses")).IsTrue();
        await Assert.That(captured.Any(request => request.Path.Contains("chat/completions", StringComparison.Ordinal))).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task MessagesClientOnGptStreamTranslates(CancellationToken ct)
    {
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async(
            [broker], Catalog(), wrapPrimary: M365HostSupport.Capture(captured));

        using HttpResponseMessage response = await M365HostSupport.PostJsonAsync(
            app.Client,
            "/v1/messages",
            """{"model":"mock-responses-only","max_tokens":64,"stream":true,"messages":[{"role":"user","content":"hi"}]}""",
            ct);
        string body = await response.Content.ReadAsStringAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(body);
        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("text/event-stream");
        await Assert.That(body).Contains("event: message_start");
        await Assert.That(Upstream(captured, "/api/v1/llmapi/responses")).IsNotNull();
        await Assert.That(captured.Any(request => request.Path == "/api/v1/llmapi/v1/messages")).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task M365Upstream401IsReturnedWithoutReacquireOrReplay(CancellationToken ct)
    {
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async(
            [broker],
            Catalog(),
            wrapPrimary: M365HostSupport.Capture(
                captured,
                outgoing => outgoing.RequestUri?.AbsolutePath == "/api/v1/llmapi/v1/messages"
                    ? Json(HttpStatusCode.Unauthorized, """{"error":{"message":"unauthorized","type":"auth"}}""")
                    : null));

        using HttpResponseMessage response = await M365HostSupport.PostJsonAsync(
            app.Client, "/v1/messages", MessagesRequest, ct);
        string body = await response.Content.ReadAsStringAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(401).Because(body);
        await Assert.That(body).Contains("unauthorized");
        await Assert.That(captured.Count(request => request.Path == "/api/v1/llmapi/v1/messages")).IsEqualTo(1);
        await Assert.That(broker.SilentCalls).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task M365Upstream403ModelNotAllowedReturnedUnchanged(CancellationToken ct)
    {
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        const string refused = """{"error":{"message":"model not allowed","type":"forbidden"}}""";
        await using TestApp app = await M365HostSupport.StartM365Async(
            [broker],
            Catalog(),
            wrapPrimary: M365HostSupport.Capture(
                captured,
                outgoing => outgoing.RequestUri?.AbsolutePath == "/api/v1/llmapi/v1/messages"
                    ? Json(HttpStatusCode.Forbidden, refused)
                    : null));

        using HttpResponseMessage response = await M365HostSupport.PostJsonAsync(
            app.Client, "/v1/messages", MessagesRequest, ct);
        string body = await response.Content.ReadAsStringAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(403);
        await Assert.That(body).IsEqualTo("{\"type\":\"error\",\"error\":{\"message\":\"model not allowed\",\"type\":\"forbidden\"}}");
        await Assert.That(captured.Count(request => request.Path == "/api/v1/llmapi/v1/messages")).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task M365Upstream400InvalidBodyReturnedUnchanged(CancellationToken ct)
    {
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        const string invalid = """{"error":{"message":"invalid body","type":"invalid_request_error"}}""";
        await using TestApp app = await M365HostSupport.StartM365Async(
            [broker],
            Catalog(),
            wrapPrimary: M365HostSupport.Capture(
                captured,
                outgoing => outgoing.RequestUri?.AbsolutePath == "/api/v1/llmapi/v1/messages"
                    ? Json(HttpStatusCode.BadRequest, invalid)
                    : null));

        using HttpResponseMessage response = await M365HostSupport.PostJsonAsync(
            app.Client, "/v1/messages", MessagesRequest, ct);
        string body = await response.Content.ReadAsStringAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(400);
        await Assert.That(body).IsEqualTo("{\"type\":\"error\",\"error\":{\"message\":\"invalid body\",\"type\":\"invalid_request_error\"}}");
    }

    [Test, Timeout(10_000)]
    public async Task M365NoChatCompletionsCallForAnyCatalogModel(CancellationToken ct)
    {
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async(
            [broker], Catalog(), wrapPrimary: M365HostSupport.Capture(captured));

        using (HttpResponseMessage messages = await M365HostSupport.PostJsonAsync(
            app.Client, "/v1/messages", MessagesRequest, ct))
        {
            await Assert.That((int)messages.StatusCode).IsEqualTo(200);
            await messages.Content.ReadAsByteArrayAsync(ct);
        }

        using (HttpResponseMessage responses = await M365HostSupport.PostJsonAsync(
            app.Client, "/responses", ResponsesRequest, ct))
        {
            await Assert.That((int)responses.StatusCode).IsEqualTo(200);
            await responses.Content.ReadAsByteArrayAsync(ct);
        }

        using (HttpResponseMessage translated = await M365HostSupport.PostJsonAsync(
            app.Client,
            "/v1/messages",
            """{"model":"mock-responses-only","max_tokens":64,"messages":[{"role":"user","content":"hi"}]}""",
            ct))
        {
            await Assert.That((int)translated.StatusCode).IsEqualTo(200);
            await translated.Content.ReadAsByteArrayAsync(ct);
        }

        await Assert.That(captured.Any(request => request.Path.Contains("chat/completions", StringComparison.Ordinal))).IsFalse();
        await Assert.That(captured.All(request => request.Host is "loki.delve.office.com" or "df.loki.delve.office.com" or "msit.loki.delve.office.com")).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task M365CatalogFetchesSelectedEndpointModelsWithM365Headers(CancellationToken ct)
    {
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async(
            [broker],
            Catalog(),
            wrapPrimary: M365HostSupport.Capture(captured),
            endpoint: new Uri(M365HostSupport.SecondEndpoint));

        M365HostSupport.M365CapturedRequest catalog = Upstream(captured, "/api/v1/llmapi/models");
        await Assert.That(catalog.Host).IsEqualTo("df.loki.delve.office.com");
        await Assert.That(catalog.Headers.GetValueOrDefault("Authorization")).IsEqualTo("Bearer " + FakeToken);
        await Assert.That(catalog.Headers.GetValueOrDefault("X-Llm-Api-Version")).IsEqualTo("2026-10-16");
        using HttpResponseMessage response = await app.Client.GetAsync("/v1/models", ct);
        string body = await response.Content.ReadAsStringAsync(ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(body).Contains(Claude);
    }

    [Test, Timeout(10_000)]
    public async Task M365CatalogRefreshUsesSameEndpoint(CancellationToken ct)
    {
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        int attempts = 0;
        await using TestApp app = await M365HostSupport.StartM365Async(
            [broker],
            Catalog(),
            wrapPrimary: M365HostSupport.Capture(
                captured,
                outgoing => outgoing.RequestUri?.AbsolutePath == "/api/v1/llmapi/models"
                    && Interlocked.Increment(ref attempts) == 1
                    ? Json(HttpStatusCode.Unauthorized, """{"error":{"message":"denied"}}""")
                    : null),
            endpoint: new Uri(M365HostSupport.SecondEndpoint));

        await Assert.That(captured.Count(request => request.Path == "/api/v1/llmapi/models")).IsEqualTo(1);
        using HttpResponseMessage response = await M365HostSupport.PostJsonAsync(
            app.Client, "/v1/messages", MessagesRequest, ct);
        string body = await response.Content.ReadAsStringAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(body);
        M365HostSupport.M365CapturedRequest[] catalogs =
            [.. captured.Where(request => request.Path == "/api/v1/llmapi/models")];
        await Assert.That(catalogs.Length).IsEqualTo(2);
        await Assert.That(catalogs.All(request => request.Host == "df.loki.delve.office.com")).IsTrue();
        await Assert.That(broker.SilentCalls).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task MessagesHeaderSetMatchesGatewayContract(CancellationToken ct)
    {
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async(
            [broker], Catalog(), wrapPrimary: M365HostSupport.Capture(captured));

        using HttpResponseMessage response = await M365HostSupport.PostJsonAsync(
            app.Client, "/v1/messages", MessagesRequest, ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await response.Content.ReadAsByteArrayAsync(ct);

        await AssertGatewayHeadersAsync(Upstream(captured, "/api/v1/llmapi/v1/messages"));
    }

    [Test, Timeout(10_000)]
    public async Task ResponsesHeaderSetMatchesGatewayContract(CancellationToken ct)
    {
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async(
            [broker], Catalog(), wrapPrimary: M365HostSupport.Capture(captured));

        using HttpResponseMessage response = await M365HostSupport.PostJsonAsync(
            app.Client, "/responses", ResponsesRequest, ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await response.Content.ReadAsByteArrayAsync(ct);

        await AssertGatewayHeadersAsync(Upstream(captured, "/api/v1/llmapi/responses"));
    }

    [Test, Timeout(10_000)]
    public async Task AnthropicBetaOnlyOverlayOnMessages(CancellationToken ct)
    {
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async(
            [broker], Catalog(), wrapPrimary: M365HostSupport.Capture(captured));

        using HttpResponseMessage response = await M365HostSupport.PostJsonAsync(
            app.Client,
            "/v1/messages",
            MessagesRequest,
            ct,
            ("anthropic-beta", "interleaved-thinking-2025-05-14"),
            ("editor-version", "vscode/9.9.9"),
            ("x-initiator", "agent"),
            ("copilot-vision-request", "true"));
        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await response.Content.ReadAsByteArrayAsync(ct);

        Dictionary<string, string> headers = Upstream(captured, "/api/v1/llmapi/v1/messages").Headers;
        await Assert.That(headers.GetValueOrDefault("anthropic-beta")).IsEqualTo("interleaved-thinking-2025-05-14");
        await Assert.That(headers.GetValueOrDefault("X-Initiator")).IsEqualTo("user");
        await Assert.That(headers.ContainsKey("editor-version")).IsFalse();
        await Assert.That(headers.ContainsKey("copilot-vision-request")).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CopilotIdentityHeadersAbsentOnAllM365Requests(CancellationToken ct)
    {
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async(
            [broker], Catalog(), wrapPrimary: M365HostSupport.Capture(captured));
        using (HttpResponseMessage messages = await M365HostSupport.PostJsonAsync(
            app.Client, "/v1/messages", MessagesRequest, ct))
        {
            await messages.Content.ReadAsByteArrayAsync(ct);
        }

        using (HttpResponseMessage responses = await M365HostSupport.PostJsonAsync(
            app.Client, "/responses", ResponsesRequest, ct))
        {
            await responses.Content.ReadAsByteArrayAsync(ct);
        }

        await Assert.That(captured.Count).IsGreaterThanOrEqualTo(3);
        foreach (M365HostSupport.M365CapturedRequest request in captured)
        {
            foreach (string excluded in ExcludedCopilotHeaders)
            {
                await Assert.That(request.Headers.ContainsKey(excluded)).IsFalse().Because($"{request.Path} {excluded}");
            }

            await Assert.That(request.Headers.GetValueOrDefault("X-Initiator")).IsEqualTo("user").Because(request.Path);
        }
    }

    [Test, Timeout(10_000)]
    public async Task UuidConversationAndClientCallIdsAreFreshPerRequest(CancellationToken ct)
    {
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async(
            [broker], Catalog(), wrapPrimary: M365HostSupport.Capture(captured));
        using (HttpResponseMessage first = await M365HostSupport.PostJsonAsync(
            app.Client, "/v1/messages", MessagesRequest, ct))
        {
            await first.Content.ReadAsByteArrayAsync(ct);
        }

        using (HttpResponseMessage second = await M365HostSupport.PostJsonAsync(
            app.Client, "/responses", ResponsesRequest, ct))
        {
            await second.Content.ReadAsByteArrayAsync(ct);
        }

        Dictionary<string, string> one = Upstream(captured, "/api/v1/llmapi/v1/messages").Headers;
        Dictionary<string, string> two = Upstream(captured, "/api/v1/llmapi/responses").Headers;
        foreach (Dictionary<string, string> headers in new[] { one, two })
        {
            await Assert.That(Guid.TryParse(headers["X-ConversationId"], out _)).IsTrue();
            await Assert.That(Guid.TryParse(headers["X-ClientCallId"], out _)).IsTrue();
            await Assert.That(headers["X-ConversationId"]).IsNotEqualTo(headers["X-ClientCallId"]);
        }

        await Assert.That(one["X-ConversationId"]).IsNotEqualTo(two["X-ConversationId"]);
        await Assert.That(one["X-ClientCallId"]).IsNotEqualTo(two["X-ClientCallId"]);
    }

    [Test, Timeout(10_000)]
    public async Task M365ResponsesMessagesOnlyModelObeysCrossWireReach(CancellationToken ct)
    {
        foreach (bool reach in new[] { true, false })
        {
            var captured = new List<M365HostSupport.M365CapturedRequest>();
            var broker = new FakeM365Broker("winrt", TimeProvider.System);
            await using TestApp app = await M365HostSupport.StartM365Async(
                [broker],
                M365HostSupport.CatalogJson((Claude, ["/v1/messages"])),
                wrapPrimary: M365HostSupport.Capture(captured),
                crossWireReach: reach);
            using HttpResponseMessage response = await M365HostSupport.PostJsonAsync(
                app.Client,
                "/responses",
                """{"model":"claude-opus-5.5","input":"hi","store":false}""",
                ct);
            string body = await response.Content.ReadAsStringAsync(ct);
            int upstreamMessages = captured.Count(request => request.Path == "/api/v1/llmapi/v1/messages");
            if (reach)
            {
                await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(body);
                await Assert.That(upstreamMessages).IsEqualTo(1);
                await Assert.That(captured.Any(request => request.Path == "/api/v1/llmapi/responses")).IsFalse();
            }
            else
            {
                await Assert.That((int)response.StatusCode).IsEqualTo(400).Because(body);
                await Assert.That(upstreamMessages).IsEqualTo(0);
                await Assert.That(captured.Any(request => request.Path == "/api/v1/llmapi/responses")).IsFalse();
            }
        }
    }

    [Test, Timeout(10_000)]
    public async Task M365TargetDoesNotUseGithubCatalogOrQuota(CancellationToken ct)
    {
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        await using TestApp app = await M365HostSupport.StartM365Async(
            [broker], Catalog(), wrapPrimary: M365HostSupport.Capture(captured));
        using (HttpResponseMessage list = await app.Client.GetAsync("/v1/models", ct))
        {
            await Assert.That((int)list.StatusCode).IsEqualTo(200);
            await list.Content.ReadAsByteArrayAsync(ct);
        }

        using (HttpResponseMessage response = await M365HostSupport.PostJsonAsync(
            app.Client, "/v1/messages", MessagesRequest, ct))
        {
            await Assert.That((int)response.StatusCode).IsEqualTo(200);
            await response.Content.ReadAsByteArrayAsync(ct);
        }

        await Assert.That(captured.Any(request => request.Path is "/copilot_internal/v2/token" or "/copilot_internal/user")).IsFalse();
        await Assert.That(captured.Any(request => request.Host is HostFixture.GitHubApiHost or HostFixture.CopilotApiHost)).IsFalse();
        await Assert.That(captured.Count(request => request.Path == "/api/v1/llmapi/models")).IsEqualTo(1);
        await Assert.That(broker.SilentCalls).IsEqualTo(1);
        await Assert.That(broker.SignInCalls).IsEqualTo(0);
    }
}
