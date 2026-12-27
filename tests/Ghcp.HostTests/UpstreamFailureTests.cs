using Ghcp.Features.UpstreamDispatch;
using Ghcp.MockUpstream;
using Microsoft.Extensions.Time.Testing;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class UpstreamFailureTests
{
    [Test, Timeout(10_000)]
    [Arguments(500)]
    [Arguments(429)]
    public async Task UpstreamErrorStatusBodyAndDiagnosticsAreForwarded(int status, CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(wrapPrimary: inner =>
        {
            var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
            return new DelegateHttpHandler(async (message, cancellationToken) =>
            {
                if (message.RequestUri?.AbsolutePath == "/chat/completions")
                {
                    var response = new HttpResponseMessage((System.Net.HttpStatusCode)status)
                    {
                        Content = new StringContent("  plain boom  ", System.Text.Encoding.UTF8, "text/plain"),
                    };
                    foreach ((string name, string value) in MockEndpointMap.ErrorHeaders)
                    {
                        response.Headers.TryAddWithoutValidation(name, value);
                    }

                    return response;
                }

                return await invoker.SendAsync(message, cancellationToken);
            });
        }, timeProvider: new FakeTimeProvider(), upstreamQueueMaxRetries: status == 429 ? 0 : 1);
        using HttpResponseMessage response = await PostS1Async(app, ct);
        byte[] body = await response.Content.ReadAsByteArrayAsync(ct);
        string expectedType = status == 429 ? "rate_limit_error" : "upstream_error";
        string expectedBody = $"{{\"error\":{{\"message\":\"plain boom\",\"type\":\"{expectedType}\"}}}}";

        await Assert.That((int)response.StatusCode).IsEqualTo(status);
        await Assert.That(System.Text.Encoding.UTF8.GetString(body)).IsEqualTo(expectedBody);
        await Assert.That(body.AsSpan().SequenceEqual(MockEndpointMap.UpstreamErrorBody)).IsFalse();
        await Assert.That(MockEndpointMap.ErrorHeaders.Length).IsGreaterThan(0);

        foreach ((string name, string value) in MockEndpointMap.ErrorHeaders)
        {
            if (name == "x-request-id")
            {
                string correlation = HeaderValue(response, name);
                await Assert.That(Guid.TryParse(correlation, out _)).IsTrue().Because($"correlation uuid {correlation}");
                await Assert.That(correlation).IsNotEqualTo(value).Because("upstream x-request-id leaked");
                continue;
            }

            await Assert.That(HeaderValue(response, name)).IsEqualTo(value);
        }
    }

    [Test]
    [Arguments(ChatPath, "{bad")]
    [Arguments(ChatPath, "{}")]
    [Arguments(MessagesPath, "{bad")]
    [Arguments(ResponsesPath, "{bad")]
    [Arguments("/v1/responses/resp_bad", "{bad")]
    public async Task InvalidSuccessfulBodyDoesNotLeakUpstreamDiagnostics(string route, string body, CancellationToken ct)
    {
        bool resource = route == "/v1/responses/resp_bad";
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock(), modelsBody: Catalog);
        Dictionary<string, string> headers = Headers("x-request-id", "invalid-body-request");
        headers["x-github-request-id"] = "invalid-body-github-request";
        headers["x-ratelimit-remaining"] = "5";
        headers["retry-after"] = "9";
        headers["x-private-upstream"] = "do not forward";
        app.Control.SetScript(resource ? route[3..] : WirePath(route), new MockScriptStep(Headers: headers, Body: body));
        using HttpResponseMessage response = resource ? await SendAsync(app, HttpMethod.Get, route, null, ct)
            : await PostAsync(app, route, ct);
        await Assert.That((int)response.StatusCode).IsEqualTo(500);
        string correlation = HeaderValue(response, "x-request-id");
        await Assert.That(Guid.TryParse(correlation, out _)).IsTrue().Because($"correlation uuid {correlation}");
        await Assert.That(correlation).IsNotEqualTo("invalid-body-request");
        await Assert.That(HeaderValue(response, "x-github-request-id")).IsEqualTo(string.Empty);
        await Assert.That(HeaderValue(response, "x-ratelimit-remaining")).IsEqualTo(string.Empty);
        await Assert.That(HeaderValue(response, "retry-after")).IsEqualTo(string.Empty);
        await Assert.That(response.Headers.Contains("x-private-upstream")).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InvalidTranslatedMessagesBodyDoesNotLeakUpstreamDiagnostics(CancellationToken ct)
    {
        await using TestApp app = await HostFixture.StartAsync(timeProvider: Clock(), modelsBody: Catalog);
        Dictionary<string, string> headers = Headers("x-request-id", "translated-invalid-request");
        headers["retry-after"] = "9";
        app.Control.SetScript(MockEndpointMap.ChatPath, new MockScriptStep(Headers: headers, Body: "{bad"));
        using HttpResponseMessage response = await PostAsync(app, MessagesPath, ct, Messages(TranslatedMessagesSource));
        await Assert.That((int)response.StatusCode).IsEqualTo(500);
        string translatedCorrelation = HeaderValue(response, "x-request-id");
        await Assert.That(Guid.TryParse(translatedCorrelation, out _)).IsTrue()
            .Because($"correlation uuid {translatedCorrelation}");
        await Assert.That(translatedCorrelation).IsNotEqualTo("translated-invalid-request");
        await Assert.That(HeaderValue(response, "retry-after")).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task RefusedUpstreamConnectionBecomesInternalError(CancellationToken ct)
    {
        var clock = new ObservingFakeTimeProvider(DateTimeOffset.UnixEpoch);
        await using TestApp app = await HostFixture.StartAsync(refuseChat: true, timeProvider: clock, jitter: static () => 0.5);
        long checkpoint = clock.TimerSequence;
        Task<HttpResponseMessage> pending = PostS1Async(app, ct);
        TimeSpan delay = TimeSpan.FromSeconds(1);
        await clock.WaitForTimerAsync(delay, checkpoint).WaitAsync(ct);
        clock.Advance(delay);
        using HttpResponseMessage response = await pending;
        string body = await response.Content.ReadAsStringAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(500);

        using var document = System.Text.Json.JsonDocument.Parse(body);
        System.Text.Json.JsonElement error = document.RootElement.GetProperty("error");

        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("error");
        await Assert.That(error.GetProperty("message").GetString()!.Contains("Connection refused", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task ALoneSurrogateObjectNameInTheUpstreamErrorBodyTakesTheFallbackEnvelope(CancellationToken ct)
    {
        const string rawBody = """{"\uD800":1}""";
        using var response = new HttpResponseMessage(System.Net.HttpStatusCode.BadGateway)
        {
            Content = new StringContent(rawBody, System.Text.Encoding.UTF8, "application/json"),
        };

        UpstreamFailureException failure = await UpstreamFailureException.FromResponseAsync(
            "Failed to get usage",
            response,
            ct);

        await Assert.That(failure.StatusCode).IsEqualTo(502);
        using var document = System.Text.Json.JsonDocument.Parse(failure.Body);
        System.Text.Json.JsonElement error = document.RootElement.GetProperty("error");
        await Assert.That(error.GetProperty("type").GetString()).IsEqualTo("upstream_error");
        await Assert.That(error.GetProperty("message").GetString()).IsEqualTo(rawBody);
    }

    private static string HeaderValue(HttpResponseMessage response, string name)
    {
        return response.Headers.TryGetValues(name, out IEnumerable<string>? values)
            ? string.Join(",", values)
            : string.Empty;
    }

    private static async Task<HttpResponseMessage> PostS1Async(TestApp app, CancellationToken ct)
    {
        byte[] requestBytes = await File.ReadAllBytesAsync(Path.Combine(app.ScenariosDirectory, "s1", "request.json"), ct);
        return await HostFixture.PostChatAsync(app.Client, "/chat/completions", requestBytes).WaitAsync(ct);
    }
}
