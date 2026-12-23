using System.Net;
using System.Net.Sockets;
using System.Text;
using Ghcp.MockUpstream;
using static Ghcp.HostTests.RecoveryRouteProbe;

namespace Ghcp.HostTests;

/// <summary>
/// A total deadline that expires while a completed 2xx payload is being projected, or while a
/// non-2xx error body is being read, must still end as the route's 504 timeout envelope.
/// </summary>
public sealed class UpstreamProjectionDeadlineTests
{
    private const string ChatJson = """
        {"id":"completion","object":"chat.completion","model":"gpt-4.1","choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}]}
        """;

    [Test, Timeout(10_000)]
    [Arguments(ChatPath)]
    [Arguments(MessagesPath)]
    public async Task TotalDeadlineDuringJsonProjectionReturns504(string route, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        string requestBody = route == MessagesPath ? Messages(TranslatedMessagesSource) : Chat();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Catalog,
            upstreamTimeoutSeconds: 3,
            wrapPrimary: inner =>
            {
                var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return new DelegateHttpHandler((request, token) =>
                    request.RequestUri?.AbsolutePath == MockEndpointMap.ChatPath
                        ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new DeadlineAdvancingContent(clock, Encoding.UTF8.GetBytes(ChatJson)),
                        })
                        : invoker.SendAsync(request, token));
            });

        using HttpResponseMessage response = await PostAsync(app, route, ct, requestBody);

        await ErrorAsync(response, 504, "timeout_error", TimeoutMessage, ct, anthropic: route == MessagesPath);
    }

    [Test, Timeout(10_000)]
    public async Task TotalDeadlineDuringUsageErrorBodyReadMapsToTimeout(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Catalog,
            upstreamTimeoutSeconds: 3,
            wrapPrimary: inner =>
            {
                var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return new DelegateHttpHandler((request, token) =>
                    request.RequestUri?.AbsolutePath == MockEndpointMap.UsagePath
                        ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                        {
                            Content = new DeadlineAdvancingFailureContent(clock),
                        })
                        : invoker.SendAsync(request, token));
            });

        using HttpResponseMessage response = await SendAsync(app, HttpMethod.Get, "/usage", null, ct);

        await ErrorAsync(response, 504, "timeout_error", TimeoutMessage, ct);
    }

    [Test, Timeout(10_000)]
    public async Task TotalDeadlineExpiringAroundProjectionStillReturns504ForTheResponsesResource(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Catalog,
            upstreamTimeoutSeconds: 3,
            wrapPrimary: Advancing(clock, "/responses/resp_bad", """{"id":"resp_ok","object":"response"}"""));

        using HttpResponseMessage response = await SendAsync(app, HttpMethod.Get, "/v1/responses/resp_bad", null, ct);

        await ErrorAsync(response, 504, "timeout_error", TimeoutMessage, ct);
    }

    [Test, Timeout(10_000)]
    public async Task TotalDeadlineExpiringAroundProjectionStillReturns504ForUsage(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Catalog,
            upstreamTimeoutSeconds: 3,
            wrapPrimary: Advancing(clock, MockEndpointMap.UsagePath, """{"copilot_plan":"individual"}"""));

        using HttpResponseMessage response = await SendAsync(app, HttpMethod.Get, "/usage", null, ct);

        await ErrorAsync(response, 504, "timeout_error", TimeoutMessage, ct);
    }

    [Test, Timeout(10_000)]
    [Arguments(ChatPath)]
    [Arguments(MessagesPath)]
    public async Task InvalidProjectedBodyUnderAnExpiredDeadlineIsATimeoutNotAnInternalError(string route, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        string requestBody = route == MessagesPath ? Messages(TranslatedMessagesSource) : Chat();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Catalog,
            upstreamTimeoutSeconds: 3,
            wrapPrimary: Advancing(clock, MockEndpointMap.ChatPath, """{"choices":"""));

        using HttpResponseMessage response = await PostAsync(app, route, ct, requestBody);

        await ErrorAsync(response, 504, "timeout_error", TimeoutMessage, ct, anthropic: route == MessagesPath);
    }

    [Test, Timeout(10_000)]
    public async Task InvalidResponsesResourceBodyUnderAnExpiredDeadlineIsATimeoutNotAnInternalError(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Catalog,
            upstreamTimeoutSeconds: 3,
            wrapPrimary: Advancing(clock, "/responses/resp_bad", """{"choices":"""));

        using HttpResponseMessage response = await SendAsync(app, HttpMethod.Get, "/v1/responses/resp_bad", null, ct);

        await ErrorAsync(response, 504, "timeout_error", TimeoutMessage, ct);
    }

    [Test, Timeout(10_000)]
    [Arguments("""{"data":""")]
    [Arguments("""{"data":[{"id":1}]}""")]
    public async Task InvalidModelCatalogUnderAnExpiredDeadlineIsATimeoutNotACatalogError(
        string catalogBody, CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        int catalogFetches = 0;
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            // Startup needs a catalog to start; the empty one is refreshed on demand, so the
            // request below re-fetches and meets the invalid body under the expired deadline.
            modelsBody: """{"data":[]}""",
            upstreamTimeoutSeconds: 3,
            wrapPrimary: inner =>
            {
                var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return new DelegateHttpHandler((request, token) =>
                    request.RequestUri?.AbsolutePath == MockEndpointMap.ModelsPath
                        && Interlocked.Increment(ref catalogFetches) > 1
                        ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new DeadlineAdvancingContent(clock, Encoding.UTF8.GetBytes(catalogBody)),
                        })
                        : invoker.SendAsync(request, token));
            });

        using HttpResponseMessage response = await SendAsync(app, HttpMethod.Get, "/models", null, ct);

        await ErrorAsync(response, 504, "timeout_error", TimeoutMessage, ct);
    }

    [Test, Timeout(10_000)]
    public async Task UsageErrorBodyReadUnderAnExpiredDeadlineIsATimeoutNotTheUpstreamStatus(CancellationToken ct)
    {
        ObservingFakeTimeProvider clock = Clock();
        await using TestApp app = await HostFixture.StartAsync(
            timeProvider: clock,
            modelsBody: Catalog,
            upstreamTimeoutSeconds: 3,
            wrapPrimary: inner =>
            {
                var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
                return new DelegateHttpHandler((request, token) =>
                    request.RequestUri?.AbsolutePath == MockEndpointMap.UsagePath
                        ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                        {
                            Content = new DeadlineAdvancingContent(
                                clock, Encoding.UTF8.GetBytes("""{"message":"too many requests"}""")),
                        })
                        : invoker.SendAsync(request, token));
            });

        using HttpResponseMessage response = await SendAsync(app, HttpMethod.Get, "/usage", null, ct);

        await ErrorAsync(response, 504, "timeout_error", TimeoutMessage, ct);
    }

    private static Func<HttpMessageHandler, HttpMessageHandler> Advancing(
        ObservingFakeTimeProvider clock, string wire, string body) => inner =>
    {
        var invoker = new HttpMessageInvoker(inner, disposeHandler: false);
        return new DelegateHttpHandler((request, token) =>
            request.RequestUri?.AbsolutePath == wire
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new DeadlineAdvancingContent(clock, Encoding.UTF8.GetBytes(body)),
                })
                : invoker.SendAsync(request, token));
    };

    private static void ExpireDeadline(ObservingFakeTimeProvider clock) => clock.Advance(TimeSpan.FromSeconds(3));

    private sealed class DeadlineAdvancingContent(ObservingFakeTimeProvider clock, byte[] body) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(
            Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            await stream.WriteAsync(body, cancellationToken);
            ExpireDeadline(clock);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = body.Length;
            return true;
        }
    }

    private sealed class DeadlineAdvancingFailureContent(ObservingFakeTimeProvider clock) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override Task SerializeToStreamAsync(
            Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            ExpireDeadline(clock);
            throw new SocketException((int)SocketError.OperationAborted);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return true;
        }
    }
}
