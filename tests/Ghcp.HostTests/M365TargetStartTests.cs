using System.CommandLine;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.M365BrokerCredential;
using Ghcp.Features.M365Command;
using Ghcp.Features.M365Target;
using Ghcp.Features.M365TargetGate;
using Ghcp.Features.StartCommand;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static Ghcp.HostTests.FakeM365Broker;

namespace Ghcp.HostTests;

public sealed class M365TargetStartTests
{
    private const string Warning =
        "Ignoring --host \"0.0.0.0\": an M365-only target listens on 127.0.0.1 because its credential is bound to this machine.";

    private static string Catalog() =>
        M365HostSupport.CatalogJson(("claude-opus-5.5", ["/v1/messages"]), ("mock-responses-only", ["/responses"]));

    private static Action<IServiceCollection> Brokers(params IM365TokenBroker[] brokers) =>
        services =>
        {
            services.RemoveAll<IM365TokenBroker>();
            foreach (IM365TokenBroker broker in brokers)
            {
                services.AddSingleton(broker);
            }
        };

    private static HttpResponseMessage Respond(HttpRequestMessage request)
    {
        string path = request.RequestUri?.AbsolutePath ?? string.Empty;
        if (path.EndsWith("/models", StringComparison.Ordinal))
        {
            return Json(HttpStatusCode.OK, Catalog());
        }

        if (path.EndsWith("/v1/messages", StringComparison.Ordinal))
        {
            return Json(HttpStatusCode.OK, "{\"id\":\"msg_1\",\"type\":\"message\",\"role\":\"assistant\",\"content\":[]}");
        }

        if (path.EndsWith("/responses", StringComparison.Ordinal))
        {
            return Json(HttpStatusCode.OK, "{\"id\":\"resp_1\",\"object\":\"response\",\"status\":\"completed\",\"output\":[]}");
        }

        return Json(HttpStatusCode.NotFound, "{}");
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static async Task<(AccountMigrationStartFixture.StartRunResult Result, List<M365HostSupport.M365CapturedRequest> Captured)>
        RunStartAsync(
            string home,
            StartCommandOptions options,
            CancellationToken ct,
            Func<string, Task>? whileBound = null)
    {
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        Func<HttpMessageHandler, HttpMessageHandler> wrap = M365HostSupport.Capture(captured);
        StartCommandOptions withHandler = options with
        {
            PrimaryHandlerFactory = () => wrap(new HostCatalogHandler(Respond)),
        };
        TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home);
        AccountMigrationStartFixture.StartRunResult result = await AccountMigrationStartFixture.StartAsync(
            withHandler,
            environment,
            whileBound,
            ct);
        return (result, captured);
    }

    private static async Task<HttpResponseMessage> SendToBoundAsync(
        string boundUrl,
        string path,
        string? host,
        HttpMethod? method = null,
        string? body = null,
        CancellationToken ct = default)
    {
        var builder = new UriBuilder(boundUrl) { Host = "127.0.0.1" };
        var request = new HttpRequestMessage(method ?? HttpMethod.Get, builder.Uri.ToString().TrimEnd('/') + path)
        {
            Content = body is null
                ? null
                : new ByteArrayContent(Encoding.UTF8.GetBytes(body))
                {
                    Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json") },
                },
        };
        if (host is not null)
        {
            request.Headers.TryAddWithoutValidation("Host", host);
        }

        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        return await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
    }

    private static async Task<(int Exit, string Output, string Error)> InvokeM365Async(
        string home,
        IReadOnlyList<IM365TokenBroker> brokers,
        CancellationToken ct,
        params string[] args)
    {
        TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var root = new RootCommand();
        root.Subcommands.Add(M365Command.Create(
            credentialFactory: null,
            output: output,
            error: error,
            environment: environment,
            configureServices: services =>
            {
                services.RemoveAll<IM365TokenBroker>();
                foreach (IM365TokenBroker broker in brokers)
                {
                    services.AddSingleton(broker);
                }
            }));
        int exit = await root.Parse(args).InvokeAsync().WaitAsync(ct);
        return (exit, output.ToString(), error.ToString());
    }

    private static void Delete(string home) => AccountMigrationStartFixture.DeleteDirectory(home);

    [Test, Timeout(10_000)]
    public async Task M365OnlyBindIgnoresNonLoopbackHostWithWarning(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-m365-bind-warning");
        try
        {
            var broker = new FakeM365Broker("winrt", TimeProvider.System);
            var options = new StartCommandOptions("0.0.0.0", null, null, null)
            {
                Upstream = "m365",
                ConfigureServices = Brokers(broker),
            };
            (AccountMigrationStartFixture.StartRunResult result, _) =
                await RunStartAsync(home, options, ct);

            await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Error);
            await Assert.That(result.BoundUrl).IsNotNull();
            await Assert.That(result.Error).Contains("ghcp: warning: " + Warning);
            await Assert.That(result.Error).DoesNotContain("exposes the proxy to the network");
        }
        finally
        {
            Delete(home);
        }
    }

    [Test, Timeout(10_000)]
    public async Task M365OnlyLoopbackHostBindsWithoutWarning(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-m365-loopback-bind");
        try
        {
            var broker = new FakeM365Broker("winrt", TimeProvider.System);
            var options = new StartCommandOptions("127.0.0.1", null, null, null)
            {
                Upstream = "m365",
                ConfigureServices = Brokers(broker),
            };
            (AccountMigrationStartFixture.StartRunResult result, _) =
                await RunStartAsync(home, options, ct);

            await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Error);
            await Assert.That(result.BoundUrl).IsNotNull();
            await Assert.That(result.Error).DoesNotContain("Ignoring --host");
            await Assert.That(result.Error).DoesNotContain("exposes the proxy to the network");
        }
        finally
        {
            Delete(home);
        }
    }

    [Test, Timeout(10_000)]
    public async Task MixedRoutingKeepsConfiguredBindHost(CancellationToken ct)
    {
        var routing = new AccountRoutingConfig(
            "base.localhost",
            "a",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["a.localhost"] = "a",
                ["m365.localhost"] = "m365",
            });
        CompiledAccountRouting compiled = AccountRoutingCompiler.Compile(routing, ["a"]);

        await Assert.That(M365TargetGateBind.IsM365OnlyRouting(compiled)).IsFalse();
        await Assert.That(M365TargetGateBind.IsM365OnlyRouting(routing.DefaultAccount, routing.Hostnames.Values)).IsFalse();
        await Assert.That(M365TargetGateBind.ResolveHost("0.0.0.0", loopbackOnly: false)).IsEqualTo("0.0.0.0");
        await Assert.That(M365TargetGateBind.Warning("0.0.0.0", loopbackOnly: false)).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UpstreamM365StartsWithNoGithubCredential(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-m365-no-gh-token");
        try
        {
            var broker = new FakeM365Broker("winrt", TimeProvider.System);
            var options = new StartCommandOptions("127.0.0.1", null, null, null)
            {
                Upstream = "m365",
                ConfigureServices = Brokers(broker),
            };
            (AccountMigrationStartFixture.StartRunResult result, List<M365HostSupport.M365CapturedRequest> captured) =
                await RunStartAsync(home, options, ct);

            await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Error);
            await Assert.That(result.BoundUrl).IsNotNull();
            await Assert.That(result.Error).DoesNotContain("--github-token");
            await Assert.That(captured.Any(request => request.Path.StartsWith("/copilot_internal/", StringComparison.Ordinal))).IsFalse();
            await Assert.That(captured.Any(request => request.Path == "/api/v1/llmapi/models")).IsTrue();
        }
        finally
        {
            Delete(home);
        }
    }

    [Test, Timeout(10_000)]
    public async Task UpstreamDefaultIsGithub(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-m365-default-github");
        try
        {
            var options = new StartCommandOptions("127.0.0.1", null, null, null);
            (AccountMigrationStartFixture.StartRunResult result, _) = await RunStartAsync(home, options, ct);

            await Assert.That(result.BoundUrl).IsNull();
            await Assert.That(result.ExitCode).IsEqualTo(2);
            await Assert.That(result.Error).Contains("--github-token");
            await Assert.That(ct.IsCancellationRequested).IsFalse();
        }
        finally
        {
            Delete(home);
        }
    }

    [Test, Timeout(10_000)]
    public async Task UpstreamOtherFallsBackToGithub(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-m365-other-github");
        try
        {
            var options = new StartCommandOptions("127.0.0.1", null, null, null)
            {
                Upstream = "not-a-target",
            };
            (AccountMigrationStartFixture.StartRunResult result, _) = await RunStartAsync(home, options, ct);

            await Assert.That(result.BoundUrl).IsNull();
            await Assert.That(result.ExitCode).IsEqualTo(2);
            await Assert.That(result.Error).Contains("--github-token");
            await Assert.That(ct.IsCancellationRequested).IsFalse();
        }
        finally
        {
            Delete(home);
        }
    }

    [Test, Timeout(10_000)]
    public async Task MscAuthAccountFlagBindsToBrokerOptions(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-m365-msc-flag");
        try
        {
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, """{"m365":{"account":"first@example.test"}}""");
            var broker = new FakeM365Broker("winrt", TimeProvider.System) { Accounts = [First, Second] };
            var options = new StartCommandOptions("127.0.0.1", null, null, null)
            {
                Upstream = "m365",
                MscAuthAccount = Second.HomeAccountId,
                ConfigureServices = Brokers(broker),
            };
            (AccountMigrationStartFixture.StartRunResult result, _) = await RunStartAsync(home, options, ct);

            await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Error);
            await Assert.That(broker.LastSilentId).IsEqualTo(Second.HomeAccountId);
        }
        finally
        {
            Delete(home);
        }
    }

    [Test, Timeout(10_000)]
    public async Task ConfigM365AccountAndUpnBindToBrokerOptions(CancellationToken ct)
    {
        foreach ((string json, string expected) in new[]
                 {
                     (
                         """{"m365":{"account":"first@example.test","upn":"second@example.test"}}""",
                         First.HomeAccountId),
                     ("""{"m365":{"upn":"second@example.test"}}""", Second.HomeAccountId),
                 })
        {
            string home = HostFixture.NewTempDirectory("ghcp-m365-config-selector");
            try
            {
                await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, json);
                var broker = new FakeM365Broker("winrt", TimeProvider.System) { Accounts = [First, Second] };
                var options = new StartCommandOptions("127.0.0.1", null, null, null)
                {
                    Upstream = "m365",
                    ConfigureServices = Brokers(broker),
                };
                (AccountMigrationStartFixture.StartRunResult result, _) = await RunStartAsync(home, options, ct);

                await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Error);
                await Assert.That(broker.LastSilentId).IsEqualTo(expected).Because(json);
            }
            finally
            {
                Delete(home);
            }
        }
    }

    [Test, Timeout(10_000)]
    public async Task ConfigAuthBackendsKeepConfiguredOrder(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-m365-config-order");
        try
        {
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, """{"m365":{"authBackends":["msal","winrt"]}}""");
            var winrt = new FakeM365Broker("winrt", TimeProvider.System);
            var msal = new FakeM365Broker("msal", TimeProvider.System);
            var options = new StartCommandOptions("127.0.0.1", null, null, null)
            {
                Upstream = "m365",
                ConfigureServices = Brokers(winrt, msal),
            };
            (AccountMigrationStartFixture.StartRunResult result, _) = await RunStartAsync(home, options, ct);

            await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Error);
            await Assert.That(msal.SilentCalls).IsEqualTo(1);
            await Assert.That(winrt.SilentCalls).IsEqualTo(0);
            await Assert.That(winrt.AvailabilityCalls).IsEqualTo(0);
        }
        finally
        {
            Delete(home);
        }
    }

    [Test, Timeout(10_000)]
    public async Task ConfigInvalidAuthBackendsFailsStartEveryOs(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-m365-config-invalid");
        try
        {
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, """{"m365":{"authBackends":["winrt","winrt"]}}""");
            var broker = new FakeM365Broker("winrt", TimeProvider.System);
            var options = new StartCommandOptions("127.0.0.1", null, null, null)
            {
                Upstream = "m365",
                ConfigureServices = Brokers(broker),
            };
            (AccountMigrationStartFixture.StartRunResult result, _) = await RunStartAsync(home, options, ct);

            await Assert.That(result.ExitCode).IsEqualTo(1);
            await Assert.That(result.BoundUrl).IsNull();
            await Assert.That(result.Error).Contains(
                "config.json m365 is invalid: m365.authBackends contains duplicate backend 'winrt'.");
            await Assert.That(broker.SilentCalls).IsEqualTo(0);
            await Assert.That(broker.AvailabilityCalls).IsEqualTo(0);
        }
        finally
        {
            Delete(home);
        }
    }

    [Test, Timeout(10_000)]
    public async Task CliAuthBackendsOverridesConfig(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-m365-cli-override");
        try
        {
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, """{"m365":{"authBackends":["msal","winrt"]}}""");
            var winrt = new FakeM365Broker("winrt", TimeProvider.System);
            var msal = new FakeM365Broker("msal", TimeProvider.System);
            (int exit, string output, string error) = await InvokeM365Async(
                home, [winrt, msal], ct, "m365", "token", "--auth-backends", "winrt", "--json");

            await Assert.That(exit).IsEqualTo(0).Because(error);
            await Assert.That(output).Contains("\"backend\":\"winrt\"");
            await Assert.That(winrt.SilentCalls).IsEqualTo(1);
            await Assert.That(msal.SilentCalls).IsEqualTo(0);
            await Assert.That(msal.AvailabilityCalls).IsEqualTo(0);
        }
        finally
        {
            Delete(home);
        }
    }

    [Test, Timeout(10_000)]
    public async Task NonWindowsValidBackendsStartUnavailable(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-m365-nonwindows");
        try
        {
            const string cause = "M365 requires the Windows token broker";
            var winrt = new UnsupportedM365TokenBroker("winrt", cause);
            var msal = new UnsupportedM365TokenBroker("msal", cause);
            var options = new StartCommandOptions("127.0.0.1", null, null, null)
            {
                Upstream = "m365",
                ConfigureServices = Brokers(winrt, msal),
            };
            int status = 0;
            string body = string.Empty;
            (AccountMigrationStartFixture.StartRunResult result, _) = await RunStartAsync(
                home,
                options,
                ct,
                async boundUrl =>
                {
                    using HttpResponseMessage response = await SendToBoundAsync(
                        boundUrl,
                        "/v1/messages",
                        host: "localhost",
                        method: HttpMethod.Post,
                        body: """{"model":"claude-opus-5.5","max_tokens":8,"messages":[{"role":"user","content":"hi"}]}""",
                        ct: ct);
                    status = (int)response.StatusCode;
                    body = await response.Content.ReadAsStringAsync(ct);
                });

            await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Error);
            await Assert.That(result.BoundUrl).IsNotNull();
            await Assert.That(status).IsEqualTo(503).Because(body);
            await Assert.That(body).Contains(cause);
            await Assert.That(result.Error).DoesNotContain("requires the Windows token broker");
        }
        finally
        {
            Delete(home);
        }
    }

    private static RoutedAccountStartupInput MixedRouting(
        IReadOnlyList<IM365TokenBroker> brokers,
        string modelsBody)
    {
        var routing = new AccountRoutingConfig(
            "base.localhost",
            "a",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["a.localhost"] = "a",
                ["m365.localhost"] = "m365",
            });
        var credentials = new Dictionary<string, RoutedAccountCredential>(StringComparer.Ordinal)
        {
            ["a"] = new("a", MockCredentials.GitHubToken, null),
        };
        return RoutedAccountStartup.Prepare(
            routing,
            credentials,
            new Uri($"https://{HostFixture.GitHubApiHost}/"),
            "individual",
            m365: new RoutedM365Settings(
                new M365BrokerOptions(["winrt"]),
                new Uri(M365HostSupport.DefaultEndpoint)));
    }

    private static async Task<(int Status, string Body)> SendHostRequestAsync(
        TestApp app,
        HttpMethod method,
        string path,
        string host,
        string? body,
        CancellationToken ct)
    {
        var request = new HttpRequestMessage(method, "http://localhost" + path)
        {
            Content = body is null
                ? null
                : new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("Host", host);
        using HttpResponseMessage response = await app.Client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    [Test, Timeout(10_000)]
    public async Task M365InitFailureLeavesGithubTargetsServing(CancellationToken ct)
    {
        var broker = new FakeM365Broker("winrt", TimeProvider.System)
        {
            Acquire = (_, _) => ValueTask.FromResult(M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Backend, "offline")),
        };
        RoutedAccountStartupInput input = MixedRouting([broker], Catalog());
        await using TestApp app = await HostFixture.StartAsync(
            routed: input,
            m365Brokers: [broker],
            upstreamQueueMaxRetries: 0);

        (int githubStatus, string githubBody) = await SendHostRequestAsync(
            app, HttpMethod.Get, "/v1/models", "a.localhost", null, ct);
        (int healthStatus, _) = await SendHostRequestAsync(app, HttpMethod.Get, "/health", "m365.localhost", null, ct);
        (int m365Status, string m365Body) = await SendHostRequestAsync(
            app,
            HttpMethod.Post,
            "/v1/messages",
            "m365.localhost",
            """{"model":"claude-opus-5.5","max_tokens":8,"messages":[{"role":"user","content":"hi"}]}""",
            ct);

        await Assert.That(githubStatus).IsEqualTo(200).Because(githubBody);
        await Assert.That(healthStatus).IsEqualTo(200);
        await Assert.That(m365Status).IsEqualTo(503).Because(m365Body);
        await Assert.That(m365Body).Contains("The Microsoft 365 target is unavailable:");
    }

    [Test, Timeout(10_000)]
    public async Task MixedRoutingBuildsGithubAndM365Targets(CancellationToken ct)
    {
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        RoutedAccountStartupInput input = MixedRouting([broker], Catalog());
        await using TestApp app = await HostFixture.StartAsync(
            routed: input,
            m365Brokers: [broker],
            upstreamQueueMaxRetries: 0);
        AccountRuntimeTable table = app.Services.GetRequiredService<AccountRuntimeTable>();

        await Assert.That(table.Runtimes.Values.Any(runtime => runtime.TargetKind == AccountTargetKind.Github)).IsTrue();
        await Assert.That(table.Runtimes.Values.Any(runtime => runtime.TargetKind == AccountTargetKind.M365)).IsTrue();
        (int githubStatus, string githubBody) = await SendHostRequestAsync(
            app, HttpMethod.Get, "/v1/models", "a.localhost", null, ct);
        (int m365Status, string m365Body) = await SendHostRequestAsync(
            app, HttpMethod.Get, "/v1/models", "m365.localhost", null, ct);
        await Assert.That(githubStatus).IsEqualTo(200).Because(githubBody);
        await Assert.That(m365Status).IsEqualTo(200).Because(m365Body);
        await Assert.That(m365Body).Contains("claude-opus-5.5");
    }

    [Test, Timeout(10_000)]
    public async Task ExplicitRoutingStartServesM365WithFakeBroker(CancellationToken ct)
    {
        var broker = new FakeM365Broker("winrt", TimeProvider.System);
        var captured = new List<M365HostSupport.M365CapturedRequest>();
        await using TestApp app = await HostFixture.StartAsync(
            routed: M365HostSupport.Route(),
            m365Brokers: [broker],
            modelsBody: Catalog(),
            wrapPrimary: M365HostSupport.Capture(captured),
            upstreamQueueMaxRetries: 0);

        (int status, string body) = await SendHostRequestAsync(
            app,
            HttpMethod.Post,
            "/v1/messages",
            "m365.localhost",
            """{"model":"claude-opus-5.5","max_tokens":8,"messages":[{"role":"user","content":"hi"}]}""",
            ct);

        await Assert.That(status).IsEqualTo(200).Because(body);
        await Assert.That(captured.Any(request => request.Path == "/api/v1/llmapi/v1/messages")).IsTrue();
        await Assert.That(broker.SilentCalls).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task M365OnlyHostnameDefaultsToM365Localhost(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-m365-hostname");
        try
        {
            var broker = new FakeM365Broker("winrt", TimeProvider.System);
            var options = new StartCommandOptions("127.0.0.1", null, null, null)
            {
                Upstream = "m365",
                ConfigureServices = Brokers(broker),
            };
            int m365Status = 0;
            int unknownStatus = 0;
            (AccountMigrationStartFixture.StartRunResult result, _) = await RunStartAsync(
                home,
                options,
                ct,
                async boundUrl =>
                {
                    using HttpResponseMessage m365 = await SendToBoundAsync(
                        boundUrl, "/health", host: "m365.localhost", ct: ct);
                    m365Status = (int)m365.StatusCode;
                    using HttpResponseMessage unknown = await SendToBoundAsync(
                        boundUrl, "/health", host: "unknown.localhost", ct: ct);
                    unknownStatus = (int)unknown.StatusCode;
                });

            await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Error);
            await Assert.That(m365Status).IsEqualTo(200);
            await Assert.That(unknownStatus).IsEqualTo(421);
        }
        finally
        {
            Delete(home);
        }
    }

    [Test, Timeout(10_000)]
    public async Task M365OnlyDefaultClientBaseIsLocalhost(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-m365-client-base");
        try
        {
            var broker = new FakeM365Broker("winrt", TimeProvider.System);
            var options = new StartCommandOptions("127.0.0.1", null, null, null)
            {
                Upstream = "m365",
                ConfigureServices = Brokers(broker),
            };
            int status = 0;
            (AccountMigrationStartFixture.StartRunResult result, _) = await RunStartAsync(
                home,
                options,
                ct,
                async boundUrl =>
                {
                    await Assert.That(new Uri(boundUrl).Host).IsEqualTo("localhost");
                    using HttpResponseMessage response = await SendToBoundAsync(
                        boundUrl, "/health", host: "localhost", ct: ct);
                    status = (int)response.StatusCode;
                });

            await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Error);
            await Assert.That(result.BoundUrl).IsNotNull();
            await Assert.That(new Uri(result.BoundUrl!).Host).IsEqualTo("localhost");
            await Assert.That(status).IsEqualTo(200);
        }
        finally
        {
            Delete(home);
        }
    }

    [Test, Timeout(10_000)]
    public async Task GheDomainIgnoredForM365Only(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-m365-ghe-ignore");
        try
        {
            var broker = new FakeM365Broker("winrt", TimeProvider.System);
            var options = new StartCommandOptions("127.0.0.1", null, null, null)
            {
                Upstream = "m365",
                GheDomain = "not a domain",
                ConfigureServices = Brokers(broker),
            };
            (AccountMigrationStartFixture.StartRunResult result, _) = await RunStartAsync(home, options, ct);

            await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Error);
            await Assert.That(result.BoundUrl).IsNotNull();
            await Assert.That(result.Error).DoesNotContain("ghe");
            await Assert.That(broker.SilentCalls).IsEqualTo(1);
        }
        finally
        {
            Delete(home);
        }
    }

    [Test, Timeout(10_000)]
    public async Task GithubCredentialFlagsIgnoredForM365Only(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-m365-gh-flags-ignore");
        try
        {
            const string ignored = "ghu_SHOULD_BE_IGNORED";
            var broker = new FakeM365Broker("winrt", TimeProvider.System);
            var options = new StartCommandOptions("127.0.0.1", null, ignored, null)
            {
                Upstream = "m365",
                ConfigureServices = Brokers(broker),
            };
            (AccountMigrationStartFixture.StartRunResult result, List<M365HostSupport.M365CapturedRequest> captured) =
                await RunStartAsync(home, options, ct);

            await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Error);
            await Assert.That(result.BoundUrl).IsNotNull();
            await Assert.That(captured.Any(request => request.Path.StartsWith("/copilot_internal/", StringComparison.Ordinal))).IsFalse();
            M365HostSupport.M365CapturedRequest catalog = captured.Single(request => request.Path == "/api/v1/llmapi/models");
            await Assert.That(catalog.Headers.GetValueOrDefault("Authorization")).IsEqualTo("Bearer " + FakeToken);
            await Assert.That(catalog.Headers.Values.Any(value => value.Contains(ignored, StringComparison.Ordinal))).IsFalse();
        }
        finally
        {
            Delete(home);
        }
    }

    [Test, Timeout(10_000)]
    public async Task M365StartupDoesNotCallQuotaOrGithubModels(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-m365-no-github-calls");
        try
        {
            var broker = new FakeM365Broker("winrt", TimeProvider.System);
            var options = new StartCommandOptions("127.0.0.1", null, null, null)
            {
                Upstream = "m365",
                ConfigureServices = Brokers(broker),
            };
            (AccountMigrationStartFixture.StartRunResult result, List<M365HostSupport.M365CapturedRequest> captured) =
                await RunStartAsync(home, options, ct);

            await Assert.That(result.ExitCode).IsEqualTo(0).Because(result.Error);
            await Assert.That(captured.Any(request => request.Path == "/copilot_internal/user")).IsFalse();
            await Assert.That(captured.Any(request => request.Path == "/copilot_internal/v2/token")).IsFalse();
            await Assert.That(captured.Any(request => request.Host is HostFixture.GitHubApiHost or HostFixture.CopilotApiHost)).IsFalse();
            await Assert.That(captured.Count(request => request.Path == "/api/v1/llmapi/models")).IsEqualTo(1);
            await Assert.That(broker.SilentCalls).IsEqualTo(1);
        }
        finally
        {
            Delete(home);
        }
    }
}
