using System.Net;
using System.Text;
using Ghcp.Features.AuthCommand;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubDeviceFlow;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Features.StartCommand;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Hosting;
using Ghcp.Kernel.UpstreamCredentials;
using Ghcp.Platform;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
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

                if (path == "/models")
                {
                    return Task.FromResult(JsonResponse(
                        """{"data":[{"id":"claude-opus-5.5","vendor":"Anthropic","name":"Claude Opus 5.5"}]}"""));
                }

                string auth = req.Headers.Authorization?.ToString() ?? string.Empty;
                if (auth == "Bearer " + FakeCopilotToken1)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
                }

                return Task.FromResult(JsonResponse("""{"ok":true}"""));
            });

            var env = new TestHostEnvironment(tempDir, new() { ["GHCP_HOME"] = tempDir });
            using var authOut = new StringWriter();
            using var authErr = new StringWriter();
            using var startOut = new StringWriter();
            using var startErr = new StringWriter();

            int authExit = await AuthCommand.RunAsync(
                new AuthCommandOptions(null, showToken, false, "https://github.test/", "https://github.api.test/"),
                env, clock, authOut, authErr,
                primaryHandlerFactory: () => handler,
                loggerFactoryOverride: loggerFactory,
                cancellationToken: ct);
            await Assert.That(authExit).IsEqualTo(0);

            var services = new ServiceCollection();
            PlatformRegistration.AddGhcpPlatform(services, env, clock);
            CopilotHttpClientSetup.AddGitHubClient(services, () => handler);
            CopilotHttpClientSetup.AddCopilotClient(services, () => handler);
            services.AddSingleton(loggerFactory);
            services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
            services.AddSingleton<GitHubTokenStore>();
            services.AddSingleton<GitHubDeviceFlowClient>();
            await using ServiceProvider sp = services.BuildServiceProvider();

            GitHubTokenOrigin resolvedToken = await StartCommand.ResolveOriginAsync(
                new StartCommandOptions("127.0.0.1", "4141", null, null, ShowToken: showToken),
                env,
                new Uri("https://github.test/"),
                new Uri("https://github.api.test/"),
                sp.GetRequiredService<IAppDataLocation>(),
                sp.GetRequiredService<GitHubTokenStore>(),
                sp.GetRequiredService<GitHubDeviceFlowClient>(),
                startOut,
                startErr,
                ct);
            await Assert.That(resolvedToken.Token).IsEqualTo(FakeGitHubToken);

            var runtimeOptions = new GhcpRuntimeOptions
            {
                Host = "127.0.0.1",
                Port = 4141,
                GitHubToken = resolvedToken.Token,
                GitHubApiBaseUrl = new Uri("https://github.api.test/"),
                ShowToken = showToken,
                PrimaryHandlerFactory = () => handler,
                TimeProvider = clock,
                ConsoleOut = startOut,
                ConsoleError = startErr,
            };
            await using WebApplication app = await GhcpApplication.CreateAsync(
                runtimeOptions,
                builder =>
                {
                    builder.WebHost.UseTestServer();
                    builder.Logging.ClearProviders();
                    builder.Logging.SetMinimumLevel(LogLevel.Trace);
                    builder.Logging.AddProvider(logProvider);
                },
                ct);

            IUpstreamBearerSource bearerSource = app.Services.GetRequiredService<IUpstreamBearerSource>();
            var dispatcher = app.Services.GetRequiredService<UpstreamDispatcher>();

            using HttpResponseMessage replayed = await dispatcher.PostAsync(
                bearerSource,
                "chat/completions",
                "{}"u8.ToArray(),
                CancellationToken.None);
            await Assert.That((int)replayed.StatusCode).IsEqualTo(200);

            failNextExchange = true;
            clock.Advance(TimeSpan.FromSeconds(1440));
            await failedRefreshObserved.Task.WaitAsync(ct);
            await WaitUntilAsync(() => logProvider.Messages.Any(m => m.Contains("Scheduled Copilot token refresh failed", StringComparison.Ordinal)), ct);

            string allLogs = string.Join("\n", logProvider.Messages);
            string authConsole = authOut.ToString() + "\n" + authErr.ToString();
            string startConsole = startOut.ToString() + "\n" + startErr.ToString();

            await Assert.That(allLogs.Contains(FakeGitHubToken, StringComparison.Ordinal)).IsFalse();
            await Assert.That(allLogs.Contains(FakeCopilotToken1, StringComparison.Ordinal)).IsFalse();
            await Assert.That(allLogs.Contains(FakeCopilotToken2, StringComparison.Ordinal)).IsFalse();

            await Assert.That(authConsole.Contains(FakeGitHubToken, StringComparison.Ordinal)).IsEqualTo(showToken);
            await Assert.That(startConsole.Contains(FakeGitHubToken, StringComparison.Ordinal)).IsEqualTo(showToken);
            await Assert.That(startConsole.Contains(FakeCopilotToken1, StringComparison.Ordinal)).IsEqualTo(showToken);
            await Assert.That(startConsole.Contains(FakeCopilotToken2, StringComparison.Ordinal)).IsEqualTo(showToken);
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
