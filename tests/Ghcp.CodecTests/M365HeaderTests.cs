using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.M365Target;

namespace Ghcp.CodecTests;

public sealed class M365HeaderTests
{
    [Test, Timeout(10_000)]
    public async Task MessagesHeadersCarryAnthropicVersionFallback(CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, M365TestSupport.Endpoint + "/v1/messages");

        M365Headers.Apply(request, "TOKEN");

        string expected = M365TestSupport.Oracle.RootElement
            .GetProperty("headers").GetProperty("template").GetProperty("anthropic-version").GetString()!;
        await Assert.That(Headers(request)["anthropic-version"]).IsEqualTo("2023-06-01");
        await Assert.That(Headers(request)["anthropic-version"]).IsEqualTo(expected);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task GatewayHeaderSetMatchesOracle(CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, M365TestSupport.Endpoint + "/v1/messages")
        {
            Content = new ByteArrayContent([]),
        };
        M365Headers.Apply(request, "TOKEN");
        Dictionary<string, string> actual = Headers(request);
        JsonElement template = M365TestSupport.Oracle.RootElement.GetProperty("headers").GetProperty("template");
        var expected = template.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.GetString()!,
            StringComparer.OrdinalIgnoreCase);

        await Assert.That(actual.Count).IsEqualTo(expected.Count);
        foreach ((string name, string value) in expected)
        {
            await Assert.That(actual.ContainsKey(name)).IsTrue().Because(name);
            if (value == "Bearer <token>")
            {
                await Assert.That(actual[name]).IsEqualTo("Bearer TOKEN").Because(name);
            }
            else if (value == "<uuid>")
            {
                await Assert.That(Guid.TryParse(actual[name], out _)).IsTrue().Because(name);
            }
            else
            {
                await Assert.That(actual[name]).IsEqualTo(value).Because(name);
            }
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AbsentCopilotAndGitHubIdentityHeaders(CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, M365TestSupport.Endpoint + "/v1/messages");

        M365Headers.Apply(request, "TOKEN", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["editor-version"] = "vscode/9.9.9",
            ["X-Initiator"] = "agent",
            ["copilot-vision-request"] = "true",
        });

        Dictionary<string, string> headers = Headers(request);
        foreach (JsonElement excluded in M365TestSupport.Oracle.RootElement.GetProperty("headers").GetProperty("excludedCopilotHeaders").EnumerateArray())
        {
            await Assert.That(headers.ContainsKey(excluded.GetString()!)).IsFalse().Because(excluded.GetString()!);
        }

        await Assert.That(headers["X-Initiator"]).IsEqualTo("user");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UuidsAreFreshDistinctPerRequest(CancellationToken ct)
    {
        var first = new HttpRequestMessage(HttpMethod.Post, M365TestSupport.Endpoint + "/v1/messages");
        var second = new HttpRequestMessage(HttpMethod.Post, M365TestSupport.Endpoint + "/responses");

        M365Headers.Apply(first, "TOKEN");
        M365Headers.Apply(second, "TOKEN");

        Dictionary<string, string> one = Headers(first);
        Dictionary<string, string> two = Headers(second);
        await Assert.That(Guid.TryParse(one["X-ConversationId"], out _)).IsTrue();
        await Assert.That(Guid.TryParse(one["X-ClientCallId"], out _)).IsTrue();
        await Assert.That(one["X-ConversationId"]).IsNotEqualTo(one["X-ClientCallId"]);
        await Assert.That(one["X-ConversationId"]).IsNotEqualTo(two["X-ConversationId"]);
        await Assert.That(one["X-ClientCallId"]).IsNotEqualTo(two["X-ClientCallId"]);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ContentTypeIsApplicationJsonOnBodylessAndBodyRequests(CancellationToken ct)
    {
        var bodyless = new HttpRequestMessage(HttpMethod.Get, M365TestSupport.Endpoint + "/models");
        var withBody = new HttpRequestMessage(HttpMethod.Post, M365TestSupport.Endpoint + "/v1/messages")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };

        M365Headers.Apply(bodyless, "TOKEN");
        M365Headers.Apply(withBody, "TOKEN");

        await Assert.That(bodyless.Content).IsNull();
        await Assert.That(withBody.Content!.Headers.ContentType!.MediaType).IsEqualTo("application/json");
        await Assert.That(Headers(bodyless).ContainsKey("content-type")).IsFalse();
        await Assert.That(Headers(withBody)["content-type"]).IsEqualTo("application/json");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CarriesXllmApiVersionFallback(CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, M365TestSupport.Endpoint + "/v1/messages");
        M365Headers.Apply(request, "TOKEN");
        string expected = M365TestSupport.Oracle.RootElement
            .GetProperty("headers").GetProperty("template").GetProperty("X-Llm-Api-Version").GetString()!;

        await Assert.That(Headers(request)["X-Llm-Api-Version"]).IsEqualTo("2026-10-16");
        await Assert.That(Headers(request)["X-Llm-Api-Version"]).IsEqualTo(expected);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task VersionConstantsMatchOracleTemplate(CancellationToken ct)
    {
        JsonElement template = M365TestSupport.Oracle.RootElement.GetProperty("headers").GetProperty("template");

        await Assert.That(M365Headers.AnthropicVersion).IsEqualTo(template.GetProperty("anthropic-version").GetString());
        await Assert.That(M365Headers.ApiVersion).IsEqualTo(template.GetProperty("X-Llm-Api-Version").GetString());
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task OverlayAppliesAnthropicBetaValue(CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, M365TestSupport.Endpoint + "/v1/messages");

        M365Headers.Apply(request, "TOKEN", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["anthropic-beta"] = "context-1m-2025-08-07",
        });

        await Assert.That(Headers(request)["anthropic-beta"]).IsEqualTo("context-1m-2025-08-07");
        await Assert.That(Headers(request).ContainsKey("anthropic-version")).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task OnlyAnthropicBetaPlanHeaderIsOverlaid(CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, M365TestSupport.Endpoint + "/v1/messages");

        M365Headers.Apply(request, "TOKEN", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["anthropic-beta"] = "context-1m-2025-08-07",
            ["X-Initiator"] = "agent",
            ["X-Interaction-Type"] = "conversation-agent",
            ["copilot-vision-request"] = "true",
            ["anthropic-version"] = "2026-10-21",
        });

        Dictionary<string, string> headers = Headers(request);
        await Assert.That(headers["anthropic-beta"]).IsEqualTo("context-1m-2025-08-07");
        await Assert.That(headers["X-Initiator"]).IsEqualTo("user");
        await Assert.That(headers["anthropic-version"]).IsEqualTo("2023-06-01");
        await Assert.That(headers.ContainsKey("X-Interaction-Type")).IsFalse();
        await Assert.That(headers.ContainsKey("copilot-vision-request")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CatalogGetSendsM365HeadersAndVersions(CancellationToken ct)
    {
        var handler = new CaptureHandler();
        var catalog = new M365Catalog();

        await catalog.LoadAsync(M365TestSupport.Dispatcher(handler), M365TestSupport.Bearer(), null, ct);

        Dictionary<string, string> headers = handler.Requests.Single();
        JsonElement template = M365TestSupport.Oracle.RootElement.GetProperty("headers").GetProperty("template");
        foreach (JsonProperty property in template.EnumerateObject())
        {
            if (string.Equals(property.Name, "content-type", StringComparison.OrdinalIgnoreCase))
            {
                await Assert.That(headers.ContainsKey(property.Name)).IsFalse().Because("bodyless GET omits content-type");
            }
            else
            {
                await Assert.That(headers.ContainsKey(property.Name)).IsTrue().Because(property.Name);
            }
        }

        await Assert.That(headers["anthropic-version"]).IsEqualTo("2023-06-01");
        await Assert.That(headers["X-Llm-Api-Version"]).IsEqualTo("2026-10-16");
        await Assert.That(headers["X-Initiator"]).IsEqualTo("user");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CatalogGetHasFreshUuidsPerFetch(CancellationToken ct)
    {
        var handler = new CaptureHandler();
        var catalog = new M365Catalog();

        await catalog.LoadAsync(M365TestSupport.Dispatcher(handler), M365TestSupport.Bearer(), null, ct);
        await catalog.LoadAsync(M365TestSupport.Dispatcher(handler), M365TestSupport.Bearer(), null, ct);

        await Assert.That(handler.Requests.Count).IsEqualTo(2);
        await Assert.That(handler.Requests[0]["X-ConversationId"]).IsNotEqualTo(handler.Requests[1]["X-ConversationId"]);
        await Assert.That(handler.Requests[0]["X-ClientCallId"]).IsNotEqualTo(handler.Requests[1]["X-ClientCallId"]);
        await Assert.That(handler.Requests[0]["X-ConversationId"]).IsNotEqualTo(handler.Requests[0]["X-ClientCallId"]);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task CatalogGetOmitsClientBetaOverlay(CancellationToken ct)
    {
        var handler = new CaptureHandler();
        var catalog = new M365Catalog();

        await catalog.LoadAsync(M365TestSupport.Dispatcher(handler), M365TestSupport.Bearer(), null, ct);

        Dictionary<string, string> headers = handler.Requests.Single();
        await Assert.That(headers.ContainsKey("anthropic-beta")).IsFalse();
        await Assert.That(headers.ContainsKey("X-Interaction-Type")).IsFalse();
        await Assert.That(headers.ContainsKey("editor-version")).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static Dictionary<string, string> Headers(HttpRequestMessage request)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in request.Headers)
        {
            headers[header.Key] = string.Join(",", header.Value);
        }

        if (request.Content is not null)
        {
            foreach (var header in request.Content.Headers)
            {
                headers[header.Key] = string.Join(",", header.Value);
            }
        }

        return headers;
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        internal List<Dictionary<string, string>> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(Headers(request));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"data":[{"id":"claude-opus-5.5","supported_endpoints":["/v1/messages"]}]}""",
                    Encoding.UTF8,
                    "application/json"),
            });
        }
    }
}
