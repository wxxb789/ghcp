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
        var clock = new ObservingFakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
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
            long poll1Sequence = clock.TimerSequence;
            Task<string> pollTask = client.PollAccessTokenAsync(GitHubBase, grant, CancellationToken.None);

            await pollSignals[1].Task.WaitAsync(ct);
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(31), poll1Sequence);
            clock.Advance(TimeSpan.FromSeconds(30));
            await YieldAsync();
            await Assert.That(pollTimes.Count).IsEqualTo(1);

            long poll2Sequence = clock.TimerSequence;
            clock.Advance(TimeSpan.FromSeconds(1));
            await pollSignals[2].Task.WaitAsync(ct);
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(36), poll2Sequence);
            clock.Advance(TimeSpan.FromSeconds(35));
            await YieldAsync();
            await Assert.That(pollTimes.Count).IsEqualTo(2);

            long poll3Sequence = clock.TimerSequence;
            clock.Advance(TimeSpan.FromSeconds(1));
            await pollSignals[3].Task.WaitAsync(ct);
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(41), poll3Sequence);
            clock.Advance(TimeSpan.FromSeconds(40));
            await YieldAsync();
            await Assert.That(pollTimes.Count).IsEqualTo(3);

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
        string tempDir = HostFixture.NewTempDirectory("ghcp-device-test");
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
        var clock = new ObservingFakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        int polls = 0;
        TaskCompletionSource[] pollSignals = Enumerable.Range(0, 4)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            .ToArray();
        long[] signalSequences = new long[pollSignals.Length];
        var handler = new DelegateHttpHandler((req, _) =>
        {
            int count = Interlocked.Increment(ref polls);
            if (count < pollSignals.Length)
            {
                signalSequences[count] = clock.TimerSequence;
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
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(31), signalSequences[1]);
            clock.Advance(TimeSpan.FromSeconds(31));
            await pollSignals[2].Task.WaitAsync(ct);
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(29), signalSequences[2]);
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
            var grant = new DeviceCodeGrant("dev-1", "CODE", new Uri("https://github.test/login/device"), ExpiresInSeconds: 70, IntervalSeconds: 30);
            Task<string> pollTask = client.PollAccessTokenAsync(GitHubBase, grant, ct);

            await pollStarted[1].Task.WaitAsync(ct);
            long interPollDelaySequence = clock.TimerSequence;
            Task interPollDelayRegistered = clock.WaitForTimerAsync(TimeSpan.FromSeconds(31), interPollDelaySequence);
            clock.Advance(TimeSpan.FromSeconds(30));
            await pollTimedOut[1].Task.WaitAsync(ct);
            await interPollDelayRegistered.WaitAsync(ct);
            await Assert.That(pollTask.IsCompleted).IsFalse();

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
        var clock = new ObservingFakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
        int pollAttempt = 0;
        TaskCompletionSource[] pollSignals = Enumerable.Range(0, 4)
            .Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            .ToArray();
        long[] signalSequences = new long[pollSignals.Length];
        var handler = new DelegateHttpHandler((req, _) =>
        {
            int n = Interlocked.Increment(ref pollAttempt);
            if (n < pollSignals.Length)
            {
                signalSequences[n] = clock.TimerSequence;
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
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(31), signalSequences[1]);
            clock.Advance(TimeSpan.FromSeconds(31));
            await pollSignals[2].Task.WaitAsync(ct);
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(31), signalSequences[2]);
            clock.Advance(TimeSpan.FromSeconds(31));

            string token = await pollTask;
            await Assert.That(token).IsEqualTo("ghu_FAKE_recovered_0001");
            await Assert.That(pollAttempt).IsEqualTo(3);
        }
    }

    [Test, Timeout(10_000)]
    public async Task LoneSurrogateStringsInTheGitHubResponsesAreControlledErrors(CancellationToken ct)
    {
        string tempDir = HostFixture.NewTempDirectory("ghcp-device-surrogate");
        try
        {
            var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
            var env = new TestHostEnvironment(tempDir, new() { ["GHCP_HOME"] = tempDir });

            var deviceCodeHandler = new DelegateHttpHandler((_, _) => Task.FromResult(JsonResponse(
                """{"device_code":"\uD800","user_code":"CODE","verification_uri":"https://github.test/login/device","expires_in":900,"interval":30}""")));
            using var out1 = new StringWriter();
            using var err1 = new StringWriter();
            int exit1 = await AuthCommand.RunAsync(
                new AuthCommandOptions(null, false, false, GitHubBase.AbsoluteUri, GitHubApiBase.AbsoluteUri),
                env, clock, out1, err1, primaryHandlerFactory: () => deviceCodeHandler, cancellationToken: ct);
            await Assert.That(exit1).IsEqualTo(1);
            using (var reader = new StringReader(err1.ToString()))
            {
                await Assert.That(reader.ReadLine()).IsEqualTo("ghcp: Failed to get device code: response is missing required fields.");
                await Assert.That(reader.ReadLine()).IsNull();
            }

            var pollHandler = new DelegateHttpHandler((req, _) => Task.FromResult(req.RequestUri!.AbsolutePath switch
            {
                "/login/device/code" => JsonResponse("""{"device_code":"dev-1","user_code":"CODE","verification_uri":"https://github.test/login/device","expires_in":900,"interval":30}"""),
                "/login/oauth/access_token" => JsonResponse("""{"access_token":"\uD800"}"""),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            }));
            using var out2 = new StringWriter();
            using var err2 = new StringWriter();
            int exit2 = await AuthCommand.RunAsync(
                new AuthCommandOptions(null, false, false, GitHubBase.AbsoluteUri, GitHubApiBase.AbsoluteUri),
                env, clock, out2, err2, primaryHandlerFactory: () => pollHandler, cancellationToken: ct);
            await Assert.That(exit2).IsEqualTo(1);
            using (var reader = new StringReader(err2.ToString()))
            {
                await Assert.That(reader.ReadLine()).IsEqualTo("ghcp: Device authorization failed: malformed response from GitHub.");
                await Assert.That(reader.ReadLine()).IsNull();
            }

            var loginHandler = new DelegateHttpHandler((req, _) => Task.FromResult(req.RequestUri!.AbsolutePath switch
            {
                "/login/device/code" => JsonResponse("""{"device_code":"dev-1","user_code":"CODE","verification_uri":"https://github.test/login/device","expires_in":900,"interval":30}"""),
                "/login/oauth/access_token" => JsonResponse("""{"access_token":"ghu_FAKE_surrogate_login_0001"}"""),
                "/user" => JsonResponse("""{"login":"\uD800"}"""),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            }));
            using var out3 = new StringWriter();
            using var err3 = new StringWriter();
            int exit3 = await AuthCommand.RunAsync(
                new AuthCommandOptions(null, false, false, GitHubBase.AbsoluteUri, GitHubApiBase.AbsoluteUri),
                env, clock, out3, err3, primaryHandlerFactory: () => loginHandler, cancellationToken: ct);
            await Assert.That(exit3).IsEqualTo(1);
            using (var reader = new StringReader(err3.ToString()))
            {
                await Assert.That(reader.ReadLine()).IsEqualTo("ghcp: Failed to verify GitHub user: response does not contain login.");
                await Assert.That(reader.ReadLine()).IsNull();
            }

            await Assert.That(File.Exists(GitHubTokenStore.CredentialsPath(tempDir))).IsFalse();
        }
        finally
        {
            DeleteDirectory(tempDir);
        }
    }

    [Test, Timeout(10_000)]
    [Arguments("device-code")]
    [Arguments("poll")]
    [Arguments("user")]
    public async Task LoneSurrogatePropertyNameInTheGitHubResponsesIsAControlledError(string flow, CancellationToken ct)
    {
        string tempDir = HostFixture.NewTempDirectory("ghcp-device-surrogate-key-" + flow);
        try
        {
            var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
            var env = new TestHostEnvironment(tempDir, new() { ["GHCP_HOME"] = tempDir });

            var handler = new DelegateHttpHandler((req, _) => Task.FromResult(req.RequestUri!.AbsolutePath switch
            {
                "/login/device/code" => flow == "device-code"
                    ? JsonResponse("""{"\uD800\uD800\uD800":1,"device_code":"dev-1","user_code":"CODE","verification_uri":"https://github.test/login/device","expires_in":900,"interval":30}""")
                    : JsonResponse("""{"device_code":"dev-1","user_code":"CODE","verification_uri":"https://github.test/login/device","expires_in":900,"interval":30}"""),
                "/login/oauth/access_token" => flow switch
                {
                    "poll" => JsonResponse("""{"\uD800\uD800\uD800":1,"access_token":"ghu_FAKE_surrogate_key_0001"}"""),
                    _ => JsonResponse("""{"access_token":"ghu_FAKE_surrogate_key_login_0001"}"""),
                },
                "/user" when flow == "user" => JsonResponse("""{"\uD800\uD800\uD800":1,"login":"octocat"}"""),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            }));

            using var outWriter = new StringWriter();
            using var errWriter = new StringWriter();
            int exit = await AuthCommand.RunAsync(
                new AuthCommandOptions(null, false, false, GitHubBase.AbsoluteUri, GitHubApiBase.AbsoluteUri),
                env, clock, outWriter, errWriter, primaryHandlerFactory: () => handler, cancellationToken: ct);
            await Assert.That(exit).IsEqualTo(1);

            string expected = flow switch
            {
                "device-code" => "ghcp: Failed to get device code: response is missing required fields.",
                "poll" => "ghcp: Device authorization failed: malformed response from GitHub.",
                _ => "ghcp: Failed to verify GitHub user: response does not contain login.",
            };
            using (var reader = new StringReader(errWriter.ToString()))
            {
                await Assert.That(reader.ReadLine()).IsEqualTo(expected);
                await Assert.That(reader.ReadLine()).IsNull();
            }

            await Assert.That(File.Exists(GitHubTokenStore.CredentialsPath(tempDir))).IsFalse();
        }
        finally
        {
            DeleteDirectory(tempDir);
        }
    }

    [Test, Timeout(10_000)]
    public async Task MalformedJsonPollAndUser401AndDeviceCodeFailureWriteNothing(CancellationToken ct)
    {
        string tempDir = HostFixture.NewTempDirectory("ghcp-device-test");
        try
        {
            var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
            var env = new TestHostEnvironment(tempDir, new() { ["GHCP_HOME"] = tempDir });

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

            var deviceFailHandler = new DelegateHttpHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
            using var out3 = new StringWriter();
            using var err3 = new StringWriter();
            int exit3 = await AuthCommand.RunAsync(
                new AuthCommandOptions(null, false, false, GitHubBase.AbsoluteUri, GitHubApiBase.AbsoluteUri),
                env, clock, out3, err3, primaryHandlerFactory: () => deviceFailHandler, cancellationToken: ct);
            await Assert.That(exit3).IsEqualTo(1);
            await Assert.That(out3.ToString()).IsEmpty();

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
            using var browserErrorReader = new StringReader(err4.ToString());
            await Assert.That(browserErrorReader.ReadLine()).IsEqualTo(
                "ghcp: could not open browser (headless); open https://github.test/login/device manually.");
            await Assert.That(browserErrorReader.ReadLine()).IsNull();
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

    private static async Task YieldAsync()
    {
        for (int i = 0; i < 5; i++)
        {
            await Task.Yield();
        }
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
