using System.Net;
using System.Text;
using Ghcp.Features.AuthCommand;
using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.UpstreamDispatch;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

public sealed class SecretHygieneTests
{
    private const string FakeGitHubToken = "ghu_FAKE_SECRET_GH_9999";
    private const string FakeCopilotToken1 = "mock-copilot-token-0001-SECRET";
    private const string FakeCopilotToken2 = "mock-copilot-token-0002-SECRET";

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task FullLifecycleNeverLogsTokensAndConsoleOnlyPrintsWithShowToken(bool showToken, CancellationToken ct)
    {
        string tempDir = NewTempDirectory();
        try
        {
            var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
            var logProvider = new CapturingLoggerProvider();
            using ILoggerFactory loggerFactory = LoggerFactory.Create(b =>
            {
                b.SetMinimumLevel(LogLevel.Trace);
                b.AddProvider(logProvider);
            });

            int exchanges = 0;
            bool failNextExchange = false;
            var failedRefreshObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var handler = new DelegateHttpHandler((req, _) =>
            {
                string path = req.RequestUri!.AbsolutePath;
                if (path == "/login/device/code")
                {
                    return Task.FromResult(JsonResponse(
                        """{"device_code":"dev-1","user_code":"CODE","verification_uri":"https://github.test/login/device","expires_in":900,"interval":30}"""));
                }

                if (path == "/login/oauth/access_token")
                {
                    return Task.FromResult(JsonResponse($"{{\"access_token\":\"{FakeGitHubToken}\"}}"));
                }

                if (path == "/user")
                {
                    return Task.FromResult(JsonResponse("""{"login":"octocat"}"""));
                }

                if (path == "/copilot_internal/v2/token")
                {
                    if (failNextExchange)
                    {
                        failNextExchange = false;
                        failedRefreshObserved.TrySetResult();
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
                    }

                    int n = Interlocked.Increment(ref exchanges);
                    string copilotToken = n == 1 ? FakeCopilotToken1 : FakeCopilotToken2;
                    long exp = clock.GetUtcNow().AddSeconds(1800).ToUnixTimeSeconds();
                    return Task.FromResult(JsonResponse(
                        $"{{\"token\":\"{copilotToken}\",\"expires_at\":{exp},\"refresh_in\":1500,\"endpoints\":{{\"api\":\"https://copilot.api.test\"}}}}"));
                }

                string auth = req.Headers.Authorization?.ToString() ?? string.Empty;
                if (auth == "Bearer " + FakeCopilotToken1)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
                }

                return Task.FromResult(JsonResponse("""{"ok":true}"""));
            });

            var env = new TestHostEnvironment(tempDir, new() { ["GHCP_HOME"] = tempDir });
            using var consoleOut = new StringWriter();
            using var consoleErr = new StringWriter();

            // 1. auth
            int authExit = await AuthCommand.RunAsync(
                new AuthCommandOptions(null, showToken, false, "https://github.test/", "https://github.api.test/"),
                env, clock, consoleOut, consoleErr,
                primaryHandlerFactory: () => handler,
                loggerFactoryOverride: loggerFactory,
                cancellationToken: ct);
            await Assert.That(authExit).IsEqualTo(0);

            // 2. start (exchange + 401 replay + failed refresh)
            var services = new ServiceCollection();
            CopilotHttpClientSetup.AddGitHubClient(services, () => handler);
            CopilotHttpClientSetup.AddCopilotClient(services, () => handler);
            services.AddSingleton(loggerFactory);
            services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
            await using ServiceProvider sp = services.BuildServiceProvider();

            await using var bearerSource = new CopilotBearerSource(
                new Uri("https://github.api.test/"),
                FakeGitHubToken,
                CopilotAccountType.Individual,
                sp.GetRequiredService<IHttpClientFactory>(),
                clock,
                showToken,
                consoleOut,
                sp.GetRequiredService<ILogger<CopilotBearerSource>>());

            await bearerSource.InitializeAsync(CancellationToken.None);
            var dispatcher = new UpstreamDispatcher(sp.GetRequiredService<IHttpClientFactory>());

            // 401 -> refresh -> replay 200
            using HttpResponseMessage replayed = await dispatcher.PostAsync(bearerSource, "chat/completions", "{}"u8.ToArray(), CancellationToken.None);
            await Assert.That((int)replayed.StatusCode).IsEqualTo(200);

            // Trigger a failed refresh via scheduled refresh and wait deterministically until it actually runs.
            failNextExchange = true;
            clock.Advance(TimeSpan.FromSeconds(1440));
            await failedRefreshObserved.Task.WaitAsync(ct);
            await WaitUntilAsync(() => logProvider.Messages.Any(m => m.Contains("Scheduled Copilot token refresh failed", StringComparison.Ordinal)), ct);

            string allLogs = string.Join("\n", logProvider.Messages);
            string allConsole = consoleOut.ToString() + "\n" + consoleErr.ToString();

            // Logs must NEVER contain any secret, regardless of --show-token.
            await Assert.That(allLogs.Contains(FakeGitHubToken, StringComparison.Ordinal)).IsFalse();
            await Assert.That(allLogs.Contains(FakeCopilotToken1, StringComparison.Ordinal)).IsFalse();
            await Assert.That(allLogs.Contains(FakeCopilotToken2, StringComparison.Ordinal)).IsFalse();

            // Console contains tokens ONLY when --show-token is true.
            await Assert.That(allConsole.Contains(FakeGitHubToken, StringComparison.Ordinal)).IsEqualTo(showToken);
            await Assert.That(allConsole.Contains(FakeCopilotToken1, StringComparison.Ordinal)).IsEqualTo(showToken);
            await Assert.That(allConsole.Contains(FakeCopilotToken2, StringComparison.Ordinal)).IsEqualTo(showToken);
        }
        finally
        {
            DeleteDirectory(tempDir);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        while (!condition())
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string NewTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ghcp-secrets-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
