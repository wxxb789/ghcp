using Ghcp.Features.UpstreamDispatch;
using Ghcp.MockUpstream;
using Microsoft.Extensions.Time.Testing;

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
            await Assert.That(HeaderValue(response, name)).IsEqualTo(value);
        }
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
