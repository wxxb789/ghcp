using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.Health;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.ModelsList;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Features.UsageStatus;
using Ghcp.Kernel.GhcpVersion;
using Ghcp.Kernel.UpstreamCredentials;
using Ghcp.MockUpstream;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class OperatorRoutesTests
{
    [Test]
    public async Task RootReturnsTheLivenessText(CancellationToken ct)
    {
        await using TestApp app = await StartAsync(ct);

        using HttpResponseMessage response = await app.Client.GetAsync("/", ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(await response.Content.ReadAsStringAsync(ct)).IsEqualTo("Server running");
        await Assert.That(response.Content.Headers.ContentType!.MediaType).IsEqualTo("text/plain");
    }

    [Test]
    public async Task HealthReportsTheTokenCatalogAndVersion(CancellationToken ct)
    {
        await using TestApp app = await StartAsync(ct);

        using HttpResponseMessage response = await app.Client.GetAsync("/health", ct);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));

        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(body.RootElement.GetProperty("status").GetString()).IsEqualTo("ok");
        await Assert.That(body.RootElement.GetProperty("copilotToken").GetBoolean()).IsTrue();
        await Assert.That(body.RootElement.GetProperty("modelsLoaded").GetBoolean()).IsTrue();
        await Assert.That(body.RootElement.GetProperty("version").GetString()).IsEqualTo(GhcpVersion.Informational);
    }

    [Test]
    public async Task TokenAndUsageAreServedFromEveryLoopbackForm(CancellationToken ct)
    {
        await using TestApp app = await StartAsync(ct);

        foreach (string address in new[] { "127.0.0.1", "127.1.2.3", "::1", "::ffff:127.0.0.1", "::ffff:127.1.2.3" })
        {
            app.Accessor.Address = IPAddress.Parse(address);

            using HttpResponseMessage token = await app.Client.GetAsync("/token", ct);
            using HttpResponseMessage usage = await app.Client.GetAsync("/usage", ct);

            await Assert.That((int)token.StatusCode).IsEqualTo(200);
            await Assert.That((int)usage.StatusCode).IsEqualTo(200);
            using JsonDocument tokenBody = JsonDocument.Parse(await token.Content.ReadAsStringAsync(ct));
            await Assert.That(tokenBody.RootElement.GetProperty("token").GetString()).IsNotEmpty();
        }

        await Assert.That(app.Control.GetPathCount(MockEndpointMap.TokenPath)).IsEqualTo(1);
    }

    [Test]
    public async Task NonLoopbackAndMissingPeersGetTheExactForbiddenBody(CancellationToken ct)
    {
        await using TestApp app = await StartAsync(ct);
        const string expected =
            """{"error":{"message":"This endpoint is reachable from the local machine only.","type":"invalid_request_error"}}""";

        foreach (string? address in new string?[] { "10.0.0.1", "::ffff:10.0.0.1", "0.0.0.0", null })
        {
            app.Accessor.Address = address is null ? null : IPAddress.Parse(address);

            using HttpResponseMessage token = await app.Client.GetAsync("/token", ct);
            using HttpResponseMessage usage = await app.Client.GetAsync("/usage", ct);

            await Assert.That((int)token.StatusCode).IsEqualTo(403);
            await Assert.That((int)usage.StatusCode).IsEqualTo(403);
            await Assert.That(await token.Content.ReadAsStringAsync(ct)).IsEqualTo(expected);
            await Assert.That(await usage.Content.ReadAsStringAsync(ct)).IsEqualTo(expected);
        }

        await Assert.That(app.Control.GetPathCount(MockEndpointMap.UsagePath)).IsEqualTo(0);
    }

    [Test]
    public async Task UsageIsRelayedByteForByteWithTheUpstreamContentType(CancellationToken ct)
    {
        await using TestApp app = await StartAsync(ct);
        app.Accessor.Address = IPAddress.Parse("127.0.0.1");

        using HttpResponseMessage response = await app.Client.GetAsync("/usage", ct);
        byte[] body = await response.Content.ReadAsByteArrayAsync(ct);

        await Assert.That((int)response.StatusCode).IsEqualTo(200);
        await Assert.That(body.AsSpan().SequenceEqual(MockEndpointMap.UsageBody)).IsTrue();
        await Assert.That(body.AsSpan().IndexOf("\"overage_count\":1.0"u8)).IsGreaterThanOrEqualTo(0);
        await Assert.That(response.Content.Headers.ContentType!.ToString()).IsEqualTo("application/json; charset=utf-8");
    }

    [Test]
    public async Task UsageWithAnInvalidJsonBodyGivesFiveHundred(CancellationToken ct)
    {
        await using TestApp app = await StartAsync(ct);
        app.Accessor.Address = IPAddress.Parse("127.0.0.1");
        await app.ControlAsync("""{"usageBody":"<html>not json</html>"}""");

        using HttpResponseMessage response = await app.Client.GetAsync("/usage", ct);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));

        await Assert.That((int)response.StatusCode).IsEqualTo(500);
        await Assert.That(body.RootElement.GetProperty("error").GetProperty("type").GetString()).IsEqualTo("error");
    }

    [Test]
    public async Task UsageUpstreamErrorUsesTheEnvelopeAndRetryAfter(CancellationToken ct)
    {
        await using TestApp app = await StartAsync(ct);
        app.Accessor.Address = IPAddress.Parse("127.0.0.1");
        await app.ControlAsync("""{"usageStatus":500}""");

        using HttpResponseMessage response = await app.Client.GetAsync("/usage", ct);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));

        await Assert.That((int)response.StatusCode).IsEqualTo(500);
        await Assert.That(body.RootElement.GetProperty("error").GetProperty("message").GetString())
            .IsEqualTo("mock upstream error");
        await Assert.That(response.Headers.GetValues("retry-after").Single()).IsEqualTo("7");
    }

    [Test]
    public async Task TokenAndUsageHaveNoV1Alias(CancellationToken ct)
    {
        await using TestApp app = await StartAsync(ct);

        using HttpResponseMessage token = await app.Client.GetAsync("/v1/token", ct);
        using HttpResponseMessage usage = await app.Client.GetAsync("/v1/usage", ct);

        await Assert.That((int)token.StatusCode).IsEqualTo(404);
        await Assert.That((int)usage.StatusCode).IsEqualTo(404);
    }

    [Test]
    public async Task ModelsReturnsTheSameListOnBothPaths(CancellationToken ct)
    {
        await using TestApp app = await StartAsync(ct);

        using HttpResponseMessage root = await app.Client.GetAsync("/models", ct);
        using HttpResponseMessage v1 = await app.Client.GetAsync("/v1/models", ct);
        byte[] rootBytes = await root.Content.ReadAsByteArrayAsync(ct);
        byte[] v1Bytes = await v1.Content.ReadAsByteArrayAsync(ct);

        await Assert.That((int)root.StatusCode).IsEqualTo(200);
        await Assert.That((int)v1.StatusCode).IsEqualTo(200);
        using JsonDocument list = JsonDocument.Parse(rootBytes);
        await Assert.That(list.RootElement.GetProperty("object").GetString()).IsEqualTo("list");
        await Assert.That(list.RootElement.GetProperty("has_more").GetBoolean()).IsFalse();
        string[] ids = list.RootElement.GetProperty("data").EnumerateArray()
            .Select(item => item.GetProperty("id").GetString()!).ToArray();
        string[] expected =
        [
            "claude-opus-5.5",
            "claude-sonnet-5",
            "claude-sonnet-4.5",
            "claude-haiku-4.5",
            "gpt-4.1",
            "grok-4.5",
            "mock-responses-only",
            "mock-chat-responses",
        ];
        await Assert.That(ids.SequenceEqual(expected)).IsTrue();
        await Assert.That(v1Bytes.AsSpan().SequenceEqual(rootBytes)).IsTrue();
    }

    [Test]
    public async Task LazyModelLoadFailureMapsToTheStatusTable(CancellationToken ct)
    {
        var handler = new HostCatalogHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"data":"nope"}""", Encoding.UTF8, "application/json"),
        });
        var catalog = new ModelCatalogCache(new UpstreamDispatcher(new HostCatalogFactory(handler), CopilotHeaders.FallbackEditorVersion, new FakeTimeProvider()), new OperatorStaticBearer());
        var modelsHandler = new ModelsListHandler(HostRuntimeFixture.Accessor(catalog: catalog));
        var context = new DefaultHttpContext { RequestAborted = ct };
        context.Response.Body = new MemoryStream();

        await modelsHandler.HandleAsync(context);

        await Assert.That(context.Response.StatusCode).IsEqualTo(500);
        using JsonDocument body = JsonDocument.Parse(((MemoryStream)context.Response.Body).ToArray());
        await Assert.That(body.RootElement.GetProperty("error").GetProperty("type").GetString()).IsEqualTo("error");
        await Assert.That(body.RootElement.GetProperty("error").GetProperty("message").GetString()).IsNotEmpty();
    }

    [Test, Timeout(10_000)]
    [Arguments(0)]
    [Arguments(1)]
    public async Task LazyModelLoadPassesTheUpstreamRateLimitStatusAndRetryAfter(int retries, CancellationToken ct)
    {
        int calls = 0;
        var handler = new HostCatalogHandler(_ =>
        {
            Interlocked.Increment(ref calls);
            var response = new HttpResponseMessage((HttpStatusCode)429)
            {
                Content = new StringContent(
                    """{"error":{"message":"slow","type":"rate_limit_error"}}""",
                    Encoding.UTF8,
                    "application/json"),
            };
            response.Headers.TryAddWithoutValidation("retry-after", "11");
            return response;
        });
        var clock = new ObservingFakeTimeProvider(DateTimeOffset.UnixEpoch);
        var dispatcher = new UpstreamDispatcher(
            new HostCatalogFactory(handler), CopilotHeaders.FallbackEditorVersion, clock,
            recovery: new UpstreamRecoveryOptions(maxRetries: retries));
        var catalog = new ModelCatalogCache(dispatcher, new OperatorStaticBearer());
        var modelsHandler = new ModelsListHandler(HostRuntimeFixture.Accessor(catalog: catalog));
        using var body = new MemoryStream();
        var context = new DefaultHttpContext { RequestAborted = ct };
        context.Response.Body = body;

        Task handling = modelsHandler.HandleAsync(context);
        if (retries != 0)
        {
            TimeSpan delay = TimeSpan.FromSeconds(11);
            await clock.WaitForTimerAsync(delay, afterSequence: 0).WaitAsync(ct);
            await Assert.That(Volatile.Read(ref calls)).IsEqualTo(1);
            clock.Advance(delay);
        }

        await handling;

        await Assert.That(context.Response.StatusCode).IsEqualTo(429);
        await Assert.That(context.Response.Headers["retry-after"].ToString()).IsEqualTo("11");
        await Assert.That(Volatile.Read(ref calls)).IsEqualTo(retries + 1);
    }

    [Test]
    public async Task UsageTransportFailureUsesTheErrorEnvelope(CancellationToken ct)
    {
        var handler = new HostCatalogHandler(_ => throw new HttpRequestException("Connection refused (mock)"));
        var dispatcher = new UpstreamDispatcher(new HostCatalogFactory(handler), CopilotHeaders.FallbackEditorVersion, new FakeTimeProvider());
        var options = new GhcpRuntimeOptions
        {
            GitHubToken = MockCredentials.GitHubToken,
            GitHubApiBaseUrl = new Uri("https://github.api.test/"),
        };
        var usageHandler = new UsageStatusHandler(
            new CopilotUsageClient(dispatcher, options.GitHubApiBaseUrl, options.GitHubToken));
        var context = new DefaultHttpContext { RequestAborted = ct };
        context.Response.Body = new MemoryStream();

        await usageHandler.HandleAsync(context);

        await Assert.That(context.Response.StatusCode).IsEqualTo(500);
        using JsonDocument body = JsonDocument.Parse(((MemoryStream)context.Response.Body).ToArray());
        await Assert.That(body.RootElement.GetProperty("error").GetProperty("type").GetString()).IsEqualTo("error");
        await Assert.That(body.RootElement.GetProperty("error").GetProperty("message").GetString())
            .Contains("Connection refused (mock)");
    }

    [Test]
    [Arguments("socket")]
    [Arguments("disposed")]
    public async Task UsageHeadersWaitUnderTheDeadlineReportsTheTimeoutEnvelope(string failure, CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        UsageStatusHandler usageHandler = UsageHandler(FailingAfterCancellation(failure), clock, TimeSpan.FromSeconds(1));
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        Task handling = usageHandler.HandleAsync(context);
        clock.Advance(TimeSpan.FromSeconds(1));
        await handling.WaitAsync(ct);

        // A bare socket error or a disposed response under the expired deadline is the timeout
        // envelope, never a local 500 for a request that arrived in time.
        await Assert.That(context.Response.StatusCode).IsEqualTo(504);
        using JsonDocument body = JsonDocument.Parse(((MemoryStream)context.Response.Body).ToArray());
        await Assert.That(body.RootElement.GetProperty("error").GetProperty("type").GetString())
            .IsEqualTo("timeout_error");
    }

    [Test]
    [Arguments("socket")]
    [Arguments("disposed")]
    public async Task UsageHeadersWaitUnderAClientAbortNeverWritesAnError(string failure, CancellationToken ct)
    {
        using var clientAbort = new CancellationTokenSource();
        UsageStatusHandler usageHandler = UsageHandler(FailingAfterCancellation(failure), new FakeTimeProvider(), null);
        var context = new DefaultHttpContext { RequestAborted = clientAbort.Token };
        context.Response.Body = new MemoryStream();

        Task handling = usageHandler.HandleAsync(context);
        clientAbort.Cancel();
        await handling.WaitAsync(ct);

        // A disconnect has priority over the deadline: nothing is written for a request nobody reads.
        await Assert.That(context.Response.HasStarted).IsFalse();
        await Assert.That(((MemoryStream)context.Response.Body).Length).IsEqualTo(0);
    }

    private static UsageStatusHandler UsageHandler(
        HttpMessageHandler handler, FakeTimeProvider clock, TimeSpan? upstreamTimeout)
    {
        var dispatcher = new UpstreamDispatcher(new HostCatalogFactory(handler), CopilotHeaders.FallbackEditorVersion,
            clock, upstreamTimeout: upstreamTimeout ?? TimeSpan.FromMinutes(30));
        var options = new GhcpRuntimeOptions
        {
            GitHubToken = MockCredentials.GitHubToken,
            GitHubApiBaseUrl = new Uri("https://github.api.test/"),
        };
        return new UsageStatusHandler(
            new CopilotUsageClient(dispatcher, options.GitHubApiBaseUrl, options.GitHubToken));
    }

    // Blocks the headers wait until the deadline or the client cancels the transport, then reports
    // the abort as the handler would.
    private static DelegateHttpHandler FailingAfterCancellation(string failure) =>
        new(async (_, token) =>
        {
            var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration registration =
                token.Register(static state => ((TaskCompletionSource)state!).TrySetResult(), canceled);
            await canceled.Task;
            throw failure switch
            {
                "socket" => new SocketException((int)SocketError.ConnectionReset),
                _ => new ObjectDisposedException("upstream response"),
            };
        });

    [Test]
    public async Task LazyModelLoadTransportFailureUsesTheErrorEnvelope(CancellationToken ct)
    {
        var handler = new HostCatalogHandler(_ => throw new HttpRequestException("Connection refused (mock)"));
        var catalog = new ModelCatalogCache(
            new UpstreamDispatcher(new HostCatalogFactory(handler), CopilotHeaders.FallbackEditorVersion, new FakeTimeProvider()),
            new OperatorStaticBearer());
        var modelsHandler = new ModelsListHandler(HostRuntimeFixture.Accessor(catalog: catalog));
        var context = new DefaultHttpContext { RequestAborted = ct };
        context.Response.Body = new MemoryStream();

        await modelsHandler.HandleAsync(context);

        await Assert.That(context.Response.StatusCode).IsEqualTo(500);
        using JsonDocument body = JsonDocument.Parse(((MemoryStream)context.Response.Body).ToArray());
        await Assert.That(body.RootElement.GetProperty("error").GetProperty("type").GetString()).IsEqualTo("error");
        await Assert.That(body.RootElement.GetProperty("error").GetProperty("message").GetString())
            .Contains("Connection refused (mock)");
    }

    [Test]
    public async Task HealthReportsBeforeAndAfterTheCatalogLoads(CancellationToken ct)
    {
        var handler = new HostCatalogHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"data":[{"id":"m"}]}""", Encoding.UTF8, "application/json"),
        });
        var catalog = new ModelCatalogCache(new UpstreamDispatcher(new HostCatalogFactory(handler), CopilotHeaders.FallbackEditorVersion, new FakeTimeProvider()), new OperatorStaticBearer());
        var bearer = new OperatorStaticBearer();
        var health = new HealthHandler(HostRuntimeFixture.Accessor(bearer, catalog));

        JsonDocument before = await RunHealthAsync(health);
        await Assert.That(before.RootElement.GetProperty("modelsLoaded").GetBoolean()).IsFalse();
        await Assert.That(before.RootElement.GetProperty("copilotToken").GetBoolean()).IsTrue();

        await catalog.InitializeAsync(ct);

        JsonDocument after = await RunHealthAsync(health);
        await Assert.That(after.RootElement.GetProperty("modelsLoaded").GetBoolean()).IsTrue();
    }

    private static async Task<JsonDocument> RunHealthAsync(HealthHandler health)
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        await health.HandleAsync(context);
        return JsonDocument.Parse(((MemoryStream)context.Response.Body).ToArray());
    }

    private static async Task<TestApp> StartAsync(CancellationToken ct)
    {
        var accessor = new RemoteIpAccessor();
        (WebApplication mock, TestServer mockServer, MockStreamGate gate) = await HostFixture.StartMockAsync();

        WebApplication ghcp = await Ghcp.Hosting.GhcpApplication.CreateAsync(
            HostFixture.GhcpOptions(mockServer.CreateHandler),
            builder =>
            {
                builder.WebHost.UseTestServer();
                builder.Services.AddSingleton(accessor);
                builder.Services.AddSingleton<IStartupFilter, RemoteIpStartupFilter>();
            },
            ct);

        await ghcp.StartAsync(ct);
        MockControlState control = mock.Services.GetRequiredService<MockControlState>();
        return new TestApp(
            ghcp,
            mock,
            ghcp.GetTestClient(),
            HostFixture.ScenariosDirectory(),
            gate,
            accessor,
            control,
            mockServer.CreateClient());
    }

    private sealed class OperatorStaticBearer : IUpstreamBearerSource
    {
        public string? CurrentToken => "static-token";

        public ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new UpstreamBearer(
                new Uri("https://copilot.api.test/"),
                "static-token",
                DateTimeOffset.UtcNow.AddHours(1)));

        public ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<UpstreamBearer?>(null);
    }
}
