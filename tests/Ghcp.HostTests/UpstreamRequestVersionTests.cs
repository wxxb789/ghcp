using System.Net;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.UpstreamCredentials;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

public sealed class UpstreamRequestVersionTests
{
    // HttpClient.DefaultRequestVersion/DefaultVersionPolicy only reach GetAsync/PostAsync; a request the
    // dispatcher builds must carry the Copilot wire version itself, and the primary handler sees what ships.
    [Test, Timeout(10_000)]
    public async Task DispatchedRequestsCarryTheCopilotWireVersion(CancellationToken ct)
    {
        var handler = new VersionCapturingHandler();
        var services = new ServiceCollection();
        CopilotHttpClientSetup.AddCopilotClient(services, () => handler);

        await using ServiceProvider provider = services.BuildServiceProvider();
        var dispatcher = new UpstreamDispatcher(
            provider.GetRequiredService<IHttpClientFactory>(),
            CopilotHeaders.FallbackEditorVersion,
            new FakeTimeProvider());
        var source = new StaticBearerSource(new UpstreamBearer(new Uri("https://copilot.api.test/"), "bearer-token", DateTimeOffset.UnixEpoch.AddHours(1)));

        await using UpstreamExchange exchange = await dispatcher.PostAsync(
            source,
            "chat/completions",
            "{}"u8.ToArray(),
            ct);

        await Assert.That((int)exchange.Response.StatusCode).IsEqualTo(200);
        await Assert.That(handler.Version).IsEqualTo(HttpVersion.Version20);
        await Assert.That(handler.VersionPolicy).IsEqualTo(HttpVersionPolicy.RequestVersionOrLower);
    }

    private sealed class StaticBearerSource(UpstreamBearer bearer) : IUpstreamBearerSource
    {
        public string? CurrentToken => bearer.Token;

        public ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken) => ValueTask.FromResult(bearer);

        public ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken) => ValueTask.FromResult<UpstreamBearer?>(null);
    }

    private sealed class VersionCapturingHandler : HttpMessageHandler
    {
        public Version Version { get; private set; } = HttpVersion.Unknown;

        public HttpVersionPolicy VersionPolicy { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Version = request.Version;
            VersionPolicy = request.VersionPolicy;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}
