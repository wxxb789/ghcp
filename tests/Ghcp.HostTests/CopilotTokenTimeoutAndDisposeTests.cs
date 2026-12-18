using System.Net;
using System.Text;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.UpstreamCredentials;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

public sealed class CopilotTokenTimeoutAndDisposeTests
{
    private static readonly Uri GitHubApiBase = new("https://github.api.test/");

    [Test, Timeout(10_000)]
    public async Task ExchangeTimeoutFiresAtThirtySecondsOnTimeProvider(CancellationToken ct)
    {
        var clock = new ObservingFakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        var requestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requestCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new DelegateHttpHandler(async (_, requestToken) =>
        {
            requestStarted.TrySetResult();
            using CancellationTokenRegistration canceled = requestToken.Register(() => requestCanceled.TrySetResult());
            var never = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration stop = requestToken.Register(() => never.TrySetCanceled(requestToken));
            return await never.Task;
        });

        var services = new ServiceCollection();
        CopilotHttpClientSetup.AddGitHubClient(services, () => handler);
        await using ServiceProvider sp = services.BuildServiceProvider();

        long initialSequence = clock.TimerSequence;
        Task<CopilotTokenLease> exchangeTask = CopilotTokenExchanger.ExchangeAsync(
            GitHubApiBase,
            "ghu_FAKE_github_0001",
            CopilotAccountType.Individual,
            CopilotHeaders.FallbackEditorVersion,
            sp.GetRequiredService<IHttpClientFactory>(),
            clock,
            CancellationToken.None);

        await requestStarted.Task.WaitAsync(ct);
        await Assert.That(clock.HasTimer(TimeSpan.FromSeconds(30), initialSequence)).IsTrue();

        clock.Advance(TimeSpan.FromSeconds(29));
        await Assert.That(requestCanceled.Task.IsCompleted).IsFalse();

        clock.Advance(TimeSpan.FromSeconds(1));
        await Assert.That(requestCanceled.Task.IsCompleted).IsTrue();

        CopilotTokenExchangeException? caught = null;
        try
        {
            await exchangeTask.WaitAsync(ct);
        }
        catch (CopilotTokenExchangeException ex)
        {
            caught = ex;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(caught!.IsTransient).IsTrue();
        await Assert.That(caught.Message.Contains("timed out", StringComparison.Ordinal)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task RefreshAfterDisposeReturnsNullWithoutStartingExchange(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        int exchanges = 0;
        bool refreshCallerEntered = false;
        var handler = new DelegateHttpHandler((_, _) =>
        {
            Interlocked.Increment(ref exchanges);
            long exp = clock.GetUtcNow().AddSeconds(1800).ToUnixTimeSeconds();
            return Task.FromResult(JsonResponse(
                $"{{\"token\":\"mock-copilot-token-{exchanges:D4}\",\"expires_at\":{exp},\"refresh_in\":1500,\"endpoints\":{{\"api\":\"https://copilot.api.test\"}}}}"));
        });

        (CopilotBearerSource source, ServiceProvider sp) = CreateSource(
            handler,
            clock,
            onRefreshCallerEntered: () => refreshCallerEntered = true);
        await using (sp)
        {
            await source.InitializeAsync(ct);
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(1);

            await source.DisposeAsync();

            UpstreamBearer? refreshed = await source.RefreshAfterUnauthorizedAsync(ct);
            await Assert.That(refreshed).IsNull();
            await Assert.That(refreshCallerEntered).IsFalse();
            await Assert.That(Volatile.Read(ref exchanges)).IsEqualTo(1);
        }
    }

    private static (CopilotBearerSource Source, ServiceProvider Provider) CreateSource(
        HttpMessageHandler handler,
        TimeProvider timeProvider,
        Action? onRefreshCallerEntered = null)
    {
        var services = new ServiceCollection();
        CopilotHttpClientSetup.AddGitHubClient(services, () => handler);
        CopilotHttpClientSetup.AddCopilotClient(services, () => handler);
        services.AddLogging();
        ServiceProvider sp = services.BuildServiceProvider();
        var source = new CopilotBearerSource(
            GitHubApiBase,
            "ghu_FAKE_github_0001",
            CopilotAccountType.Individual,
            CopilotHeaders.FallbackEditorVersion,
            sp.GetRequiredService<IHttpClientFactory>(),
            timeProvider,
            showToken: false,
            TextWriter.Null,
            sp.GetRequiredService<ILogger<CopilotBearerSource>>(),
            onRefreshCallerEntered);
        return (source, sp);
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}
