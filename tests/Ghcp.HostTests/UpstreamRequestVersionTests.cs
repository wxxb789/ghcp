using System.Net;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.UpstreamCredentials;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

public sealed class UpstreamRequestVersionTests
{
    // HttpClient.DefaultRequestVersion/DefaultVersionPolicy only reach GetAsync/PostAsync; a request the
    // dispatcher builds must carry the Copilot wire version itself, and the primary handler sees what ships.
    [Test]
    public async Task DispatchedRequestsCarryTheCopilotWireVersion()
    {
        var handler = new VersionCapturingHandler();
        var services = new ServiceCollection();
        CopilotHttpClientSetup.AddCopilotClient(services, () => handler);

        await using ServiceProvider provider = services.BuildServiceProvider();
        var dispatcher = new UpstreamDispatcher(
            provider.GetRequiredService<IHttpClientFactory>(),
            CopilotHeaders.FallbackEditorVersion);
        var source = new StaticBearerSource(new UpstreamBearer(new Uri("https://copilot.api.test/"), "bearer-token", DateTimeOffset.UtcNow.AddHours(1)));

        using HttpResponseMessage response = await dispatcher.PostAsync(
            source,
            "chat/completions",
            "{}"u8.ToArray(),
            CancellationToken.None);

        await Assert.That((int)response.StatusCode).IsEqualTo(200);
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
