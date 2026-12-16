using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AuthCommand;
using Ghcp.Features.GitHubDeviceFlow;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

public sealed class DeviceFlowTests
{
    private static readonly Uri GitHubBase = new("https://github.test/");
    private static readonly Uri GitHubApiBase = new("https://github.api.test/");

    [Test, Timeout(10_000)]
    public async Task PendingPollsAtIntervalPlusOneAndSlowDownAddsFiveSecondsCumulatively(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        var pollTimes = new List<DateTimeOffset>();
        var script = new Queue<string>(["authorization_pending", "slow_down", "slow_down", "token"]);
        TaskCompletionSource[] pollSignals = Enumerable.Range(0, 5)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            .ToArray();

        var handler = new DelegateHttpHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/login/device/code")
            {
                return Task.FromResult(JsonResponse(
                    """{"device_code":"dev-1","user_code":"ABCD-1234","verification_uri":"https://github.test/login/device","expires_in":900,"interval":30}"""));
            }

            if (req.RequestUri.AbsolutePath == "/login/oauth/access_token")
            {
                pollTimes.Add(clock.GetUtcNow());
                pollSignals[pollTimes.Count].TrySetResult();
                string next = script.Dequeue();
                return Task.FromResult(next == "token"
                    ? JsonResponse("""{"access_token":"ghu_FAKE_device_0001"}""")
                    : JsonResponse($"{{\"error\":\"{next}\"}}"));
            }

            if (req.RequestUri.AbsolutePath == "/user")
            {
                return Task.FromResult(JsonResponse("""{"login":"octocat"}"""));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        (GitHubDeviceFlowClient client, ServiceProvider sp) = CreateClient(handler, clock);
        await using (sp)
        {
            DeviceCodeGrant grant = await client.RequestDeviceCodeAsync(GitHubBase, CancellationToken.None);
            Task<string> pollTask = client.PollAccessTokenAsync(GitHubBase, grant, CancellationToken.None);

            // Poll 1 happened at t=0 (pending -> next delay 31s)
            await pollSignals[1].Task.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(30));
            await YieldAsync();
            await Assert.That(pollTimes.Count).IsEqualTo(1);

            // t=31 -> Poll 2 (slow_down -> interval becomes 31+5 = 36s)
            clock.Advance(TimeSpan.FromSeconds(1));
            await pollSignals[2].Task.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(35));
            await YieldAsync();
            await Assert.That(pollTimes.Count).IsEqualTo(2);

            // t=67 -> Poll 3 (slow_down -> interval becomes 36+5 = 41s)
            clock.Advance(TimeSpan.FromSeconds(1));
            await pollSignals[3].Task.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(40));
            await YieldAsync();
            await Assert.That(pollTimes.Count).IsEqualTo(3);

            // t=108 -> Poll 4 (token)
            clock.Advance(TimeSpan.FromSeconds(1));
            string token = await pollTask;
            await Assert.That(token).IsEqualTo("ghu_FAKE_device_0001");
            await Assert.That(pollTimes.Count).IsEqualTo(4);
            await Assert.That((pollTimes[1] - pollTimes[0]).TotalSeconds).IsEqualTo(31);
            await Assert.That((pollTimes[2] - pollTimes[1]).TotalSeconds).IsEqualTo(36);
            await Assert.That((pollTimes[3] - pollTimes[2]).TotalSeconds).IsEqualTo(41);
        }
    }

    [Test, Timeout(10_000)]
    [Arguments("expired_token", "expired_token")]
    [Arguments("access_denied", "access_denied")]
    [Arguments("incorrect_device_code", "incorrect_device_code")]
    public async Task TerminalPollErrorsStopImmediatelyAndWriteNothing(string errorCode, string expectedText, CancellationToken ct)
    {
        string tempDir = NewTempDirectory();
        try
        {
            var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
            int polls = 0;
            var handler = new DelegateHttpHandler((req, _) =>
            {
                if (req.RequestUri!.AbsolutePath == "/login/device/code")
                {
                    return Task.FromResult(JsonResponse(
                        """{"device_code":"dev-1","user_code":"ABCD-1234","verification_uri":"https://github.test/login/device","expires_in":900,"interval":30}"""));
                }

                if (req.RequestUri.AbsolutePath == "/login/oauth/access_token")
                {
                    polls++;
                    return Task.FromResult(JsonResponse($"{{\"error\":\"{errorCode}\"}}"));
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            var env = new TestHostEnvironment(tempDir, new() { ["GHCP_HOME"] = tempDir });
            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            int exit = await AuthCommand.RunAsync(
                new AuthCommandOptions(null, false, false, GitHubBase.AbsoluteUri, GitHubApiBase.AbsoluteUri),
                env,
                clock,
                outWriter,
                errWriter,
                primaryHandlerFactory: () => handler,
                cancellationToken: ct);

            await Assert.That(exit).IsEqualTo(1);
            await Assert.That(polls).IsEqualTo(1);
            await Assert.That(errWriter.ToString().Contains(expectedText, StringComparison.Ordinal)).IsTrue();
            await Assert.That(File.Exists(GitHubTokenStore.CredentialsPath(tempDir))).IsFalse();
        }
        finally
        {
            DeleteDirectory(tempDir);
        }
    }

    [Test, Timeout(10_000)]
    public async Task PollPassingExpiresInDeadlineStopsWithExpiredErrorAndWritesNothing(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        int polls = 0;
        TaskCompletionSource[] pollSignals = Enumerable.Range(0, 4)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            .ToArray();
        var handler = new DelegateHttpHandler((req, _) =>
        {
            int count = Interlocked.Increment(ref polls);
            if (count < pollSignals.Length)
            {
                pollSignals[count].TrySetResult();
            }

            return Task.FromResult(JsonResponse("""{"error":"authorization_pending"}"""));
        });

        (GitHubDeviceFlowClient client, ServiceProvider sp) = CreateClient(handler, clock);
        await using (sp)
        {
            var grant = new DeviceCodeGrant("dev-1", "CODE", new Uri("https://github.test/login/device"), ExpiresInSeconds: 60, IntervalSeconds: 30);
            Task<string> pollTask = client.PollAccessTokenAsync(GitHubBase, grant, CancellationToken.None);

            await pollSignals[1].Task.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(31));
            await pollSignals[2].Task.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(29));

            GitHubDeviceFlowException? caught = null;
            try
            {
                await pollTask;
            }
            catch (GitHubDeviceFlowException ex)
            {
                caught = ex;
            }

            await Assert.That(caught).IsNotNull();
            await Assert.That(caught!.Message.Contains("expired_token", StringComparison.Ordinal)).IsTrue();
            await Assert.That(polls).IsEqualTo(2);
        }
    }

    [Test, Timeout(10_000)]
    public async Task HangingPollTimesOutPerRequestAndDeadlineStillEndsFlow(CancellationToken ct)
    {
        var clock = new ObservingFakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        int pollStarts = 0;
        int pollTimeouts = 0;
        TaskCompletionSource[] pollStarted = Enumerable.Range(0, 4)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            .ToArray();
        TaskCompletionSource[] pollTimedOut = Enumerable.Range(0, 4)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            .ToArray();

        // Handler never completes on its own; only cancels when the per-request poll timeout fires.
        var handler = new DelegateHttpHandler(async (_, reqCt) =>
        {
            int n = Interlocked.Increment(ref pollStarts);
            if (n < pollStarted.Length)
            {
                pollStarted[n].TrySetResult();
            }

            var never = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            using CancellationTokenRegistration reg = reqCt.Register(() =>
            {
                Interlocked.Increment(ref pollTimeouts);
                if (n < pollTimedOut.Length)
                {
                    pollTimedOut[n].TrySetResult();
                }

                never.TrySetCanceled(reqCt);
            });
            return await never.Task;
        });

        (GitHubDeviceFlowClient client, ServiceProvider sp) = CreateClient(handler, clock);
        await using (sp)
        {
            // interval=30 -> intervalSeconds=31 -> per-request timeout cap = 30s; expires_in=70s.
            var grant = new DeviceCodeGrant("dev-1", "CODE", new Uri("https://github.test/login/device"), ExpiresInSeconds: 70, IntervalSeconds: 30);
            Task<string> pollTask = client.PollAccessTokenAsync(GitHubBase, grant, ct);

            // Poll 1 starts at t=0 and hangs; advancing 30s fires its per-request timeout (not yet at 70s deadline).
            await pollStarted[1].Task.WaitAsync(ct);
            Task interPollDelayRegistered = clock.WaitForTimerWithDueTimeAsync(TimeSpan.FromSeconds(31));
            clock.Advance(TimeSpan.FromSeconds(30));
            await pollTimedOut[1].Task.WaitAsync(ct);
            // Deterministically wait until PollAccessTokenAsync has registered its 31s inter-poll Task.Delay timer!
            await interPollDelayRegistered.WaitAsync(ct);
            await Assert.That(pollTask.IsCompleted).IsFalse();

            // Next poll waits interval (31s) -> t=61s; remaining deadline is 9s (< 30s), so poll 2 times out at t=70s and ends the flow.
            clock.Advance(TimeSpan.FromSeconds(31));
            await pollStarted[2].Task.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(9));
            await pollTimedOut[2].Task.WaitAsync(ct);

            GitHubDeviceFlowException? caught = null;
            try
            {
                await pollTask.WaitAsync(ct);
            }
            catch (GitHubDeviceFlowException ex)
            {
                caught = ex;
            }

            await Assert.That(caught).IsNotNull();
            await Assert.That(caught!.Message.Contains("expired_token", StringComparison.Ordinal)).IsTrue();
            await Assert.That(Volatile.Read(ref pollTimeouts)).IsEqualTo(2);
        }
    }

    [Test, Timeout(10_000)]
    public async Task FiveHundredAndTransportErrorKeepPollingUntilToken(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        int pollAttempt = 0;
        TaskCompletionSource[] pollSignals = Enumerable.Range(0, 4)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            .ToArray();
        var handler = new DelegateHttpHandler((req, _) =>
        {
            int n = Interlocked.Increment(ref pollAttempt);
            if (n < pollSignals.Length)
            {
                pollSignals[n].TrySetResult();
            }

            return n switch
            {
                1 => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)),
                2 => Task.FromException<HttpResponseMessage>(new HttpRequestException("transient reset")),
                _ => Task.FromResult(JsonResponse("""{"access_token":"ghu_FAKE_recovered_0001"}""")),
            };
        });

        (GitHubDeviceFlowClient client, ServiceProvider sp) = CreateClient(handler, clock);
        await using (sp)
        {
            var grant = new DeviceCodeGrant("dev-1", "CODE", new Uri("https://github.test/login/device"), ExpiresInSeconds: 300, IntervalSeconds: 30);
            Task<string> pollTask = client.PollAccessTokenAsync(GitHubBase, grant, CancellationToken.None);

            await pollSignals[1].Task.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(31));
            await pollSignals[2].Task.WaitAsync(ct);
            clock.Advance(TimeSpan.FromSeconds(31));

            string token = await pollTask;
            await Assert.That(token).IsEqualTo("ghu_FAKE_recovered_0001");
            await Assert.That(pollAttempt).IsEqualTo(3);
        }
    }

    [Test, Timeout(10_000)]
    public async Task MalformedJsonPollAndUser401AndDeviceCodeFailureWriteNothing(CancellationToken ct)
    {
        string tempDir = NewTempDirectory();
        try
        {
            var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
            var env = new TestHostEnvironment(tempDir, new() { ["GHCP_HOME"] = tempDir });

            // 1. Malformed 200 JSON during poll
            var malformedHandler = new DelegateHttpHandler((req, _) =>
                Task.FromResult(req.RequestUri!.AbsolutePath == "/login/device/code"
                    ? JsonResponse("""{"device_code":"dev-1","user_code":"CODE","verification_uri":"https://github.test/login/device","expires_in":900,"interval":30}""")
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>bad</html>", Encoding.UTF8, "text/html") }));

            using var out1 = new StringWriter();
            using var err1 = new StringWriter();
            int exit1 = await AuthCommand.RunAsync(
                new AuthCommandOptions(null, false, false, GitHubBase.AbsoluteUri, GitHubApiBase.AbsoluteUri),
                env, clock, out1, err1, primaryHandlerFactory: () => malformedHandler, cancellationToken: ct);
            await Assert.That(exit1).IsEqualTo(1);
            await Assert.That(err1.ToString().Contains("malformed", StringComparison.OrdinalIgnoreCase)).IsTrue();
            await Assert.That(File.Exists(GitHubTokenStore.CredentialsPath(tempDir))).IsFalse();

            // 2. /user returns 401 -> nothing written
            var user401Handler = new DelegateHttpHandler((req, _) =>
                Task.FromResult(req.RequestUri!.AbsolutePath switch
                {
                    "/login/device/code" => JsonResponse("""{"device_code":"dev-1","user_code":"CODE","verification_uri":"https://github.test/login/device","expires_in":900,"interval":30}"""),
                    "/login/oauth/access_token" => JsonResponse("""{"access_token":"ghu_FAKE_bad_user_0001"}"""),
                    "/user" => new HttpResponseMessage(HttpStatusCode.Unauthorized),
                    _ => new HttpResponseMessage(HttpStatusCode.NotFound),
                }));

            using var out2 = new StringWriter();
            using var err2 = new StringWriter();
            int exit2 = await AuthCommand.RunAsync(
                new AuthCommandOptions(null, false, false, GitHubBase.AbsoluteUri, GitHubApiBase.AbsoluteUri),
                env, clock, out2, err2, primaryHandlerFactory: () => user401Handler, cancellationToken: ct);
            await Assert.That(exit2).IsEqualTo(1);
            await Assert.That(File.Exists(GitHubTokenStore.CredentialsPath(tempDir))).IsFalse();

            // 3. Device code request fails -> exit 1 before any code printed
            var deviceFailHandler = new DelegateHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
            using var out3 = new StringWriter();
            using var err3 = new StringWriter();
            int exit3 = await AuthCommand.RunAsync(
                new AuthCommandOptions(null, false, false, GitHubBase.AbsoluteUri, GitHubApiBase.AbsoluteUri),
                env, clock, out3, err3, primaryHandlerFactory: () => deviceFailHandler, cancellationToken: ct);
            await Assert.That(exit3).IsEqualTo(1);
            await Assert.That(out3.ToString()).IsEmpty();

            // 4. OpenBrowser failure prints one line and polling still succeeds
            var okHandler = new DelegateHttpHandler((req, _) =>
                Task.FromResult(req.RequestUri!.AbsolutePath switch
                {
                    "/login/device/code" => JsonResponse("""{"device_code":"dev-1","user_code":"CODE","verification_uri":"https://github.test/login/device","expires_in":900,"interval":30}"""),
                    "/login/oauth/access_token" => JsonResponse("""{"access_token":"ghu_FAKE_browser_ok_0001"}"""),
                    "/user" => JsonResponse("""{"login":"octocat"}"""),
                    _ => new HttpResponseMessage(HttpStatusCode.NotFound),
                }));
            var failingBrowser = new TestBrowserLauncher { ThrowOnOpen = new InvalidOperationException("headless") };
            using var out4 = new StringWriter();
            using var err4 = new StringWriter();
            int exit4 = await AuthCommand.RunAsync(
                new AuthCommandOptions(null, false, OpenBrowser: true, GitHubBase.AbsoluteUri, GitHubApiBase.AbsoluteUri),
                env, clock, out4, err4, primaryHandlerFactory: () => okHandler, processLauncherOverride: failingBrowser, cancellationToken: ct);
            await Assert.That(exit4).IsEqualTo(0);
            await Assert.That(failingBrowser.OpenedUrls.Count).IsEqualTo(1);
            await Assert.That(err4.ToString().Contains("could not open browser", StringComparison.Ordinal)).IsTrue();
            await Assert.That(File.Exists(GitHubTokenStore.CredentialsPath(tempDir))).IsTrue();
        }
        finally
        {
            DeleteDirectory(tempDir);
        }
    }

    [Test, Timeout(10_000)]
    public async Task WrongDeviceCodeCheckedByMockStopsWithIncorrectDeviceCode(CancellationToken ct)
    {
        var mockOptions = new MockUpstreamOptions
        {
            Port = 4141,
            ScenariosDirectory = HostFixture.ScenariosDirectory(),
            DeviceScript = "token",
        };

        var app = MockUpstreamApplication.Create(mockOptions, b => b.WebHost.UseTestServer());
        await app.StartAsync(ct);
        try
        {
            var server = (Microsoft.AspNetCore.TestHost.TestServer)app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>();
            var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
            (GitHubDeviceFlowClient client, ServiceProvider sp) = CreateClient(server.CreateHandler(), clock);
            await using (sp)
            {
                var wrongGrant = new DeviceCodeGrant("wrong-code", "FAKE-0001", new Uri("http://127.0.0.1:4141/login/device"), 900, 30);
                GitHubDeviceFlowException? caught = null;
                try
                {
                    await client.PollAccessTokenAsync(new Uri("http://127.0.0.1:4141/"), wrongGrant, CancellationToken.None);
                }
                catch (GitHubDeviceFlowException ex)
                {
                    caught = ex;
                }

                await Assert.That(caught).IsNotNull();
                await Assert.That(caught!.Message.Contains("incorrect_device_code", StringComparison.Ordinal)).IsTrue();
            }
        }
        finally
        {
            await HostFixture.StopAsync(app);
        }
    }

    private static (GitHubDeviceFlowClient Client, ServiceProvider Provider) CreateClient(
        HttpMessageHandler handler,
        TimeProvider timeProvider,
        ILoggerFactory? loggerFactory = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(timeProvider);
        services.AddSingleton<IExternalProcessLauncher>(new TestBrowserLauncher());
        if (loggerFactory is not null)
        {
            services.AddSingleton(loggerFactory);
            services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        }
        else
        {
            services.AddLogging();
        }

        CopilotHttpClientSetup.AddGitHubClient(services, () => handler);
        services.AddSingleton<GitHubDeviceFlowClient>();
        ServiceProvider sp = services.BuildServiceProvider();
        return (sp.GetRequiredService<GitHubDeviceFlowClient>(), sp);
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class ObservingFakeTimeProvider : FakeTimeProvider
    {
        private readonly object _gate = new();
        private readonly List<(TimeSpan ExpectedDueTime, TaskCompletionSource Signal)> _waiters = [];

        public ObservingFakeTimeProvider(DateTimeOffset start)
            : base(start)
        {
        }

        public Task WaitForTimerWithDueTimeAsync(TimeSpan dueTime)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                _waiters.Add((dueTime, tcs));
            }

            return tcs.Task;
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = base.CreateTimer(callback, state, dueTime, period);
            List<TaskCompletionSource>? toSignal = null;
            lock (_gate)
            {
                for (int i = _waiters.Count - 1; i >= 0; i--)
                {
                    if (_waiters[i].ExpectedDueTime == dueTime)
                    {
                        toSignal ??= [];
                        toSignal.Add(_waiters[i].Signal);
                        _waiters.RemoveAt(i);
                    }
                }
            }

            if (toSignal is not null)
            {
                foreach (TaskCompletionSource signal in toSignal)
                {
                    signal.TrySetResult();
                }
            }

            return timer;
        }
    }

    private static async Task YieldAsync()
    {
        for (int i = 0; i < 5; i++)
        {
            await Task.Yield();
        }
    }

    private static string NewTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ghcp-device-test-{Guid.NewGuid():N}");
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
