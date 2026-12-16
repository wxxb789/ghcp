using System.Text;
using Ghcp.Features.CheckUsageCommand;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.MockUpstream;
using Ghcp.Platform;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Ghcp.HostTests;

public sealed class CheckUsageCommandTests
{
    private const string DefaultConfig =
        """{"editorVersionUrl":"off","editorVersionLocalProbe":false}""";

    private const string FakeGitHubToken = "ghu_FAKE_CHECK_USAGE_SECRET_0001";

    [Test, Timeout(15_000)]
    public async Task TheFullFixturePrintsTheExactLines(CancellationToken ct)
    {
        (WebApplication mock, TestServer server, _) = await HostFixture.StartMockAsync();
        string home = NewHome(DefaultConfig);

        try
        {
            (int exit, string stdout, _) = await RunAsync(home, server, ct);

            await Assert.That(exit).IsEqualTo(0);
            await Assert.That(stdout).IsEqualTo(
                "Copilot Usage (plan: individual)\n"
                + "Quota resets: 2026-02-01\n"
                + "\n"
                + "Quotas:\n"
                + "  Premium: 3/300 used (1.0% used, 99.0% remaining)\n"
                + "  Chat: 0/0 used (0.0% used, 100.0% remaining)\n"
                + "  Completions: 750/1000 used (75.0% used, 25.0% remaining)\n");
            await Assert.That(mock.Services.GetRequiredService<MockControlState>()
                .GetPathCount(MockEndpointMap.UsagePath)).IsEqualTo(1);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
            await HostFixture.StopAsync(mock);
        }
    }

    [Test, Timeout(15_000)]
    public async Task AnUpstream500ExitsOneWithTheFailurePrefixAndNoSecret(CancellationToken ct)
    {
        (WebApplication mock, TestServer server, _) = await HostFixture.StartMockAsync();
        string home = NewHome(DefaultConfig);

        try
        {
            using HttpClient mockClient = server.CreateClient();
            using var content = new StringContent(
                """{"usageStatus":500}""",
                Encoding.UTF8,
                "application/json");
            using HttpResponseMessage control = await mockClient.PostAsync(MockEndpointMap.ControlPath, content, ct);
            await Assert.That((int)control.StatusCode).IsEqualTo(204);

            (int exit, string stdout, string stderr) = await RunAsync(
                home,
                server,
                ct,
                githubToken: FakeGitHubToken);

            await Assert.That(exit).IsEqualTo(1);
            await Assert.That(stdout).IsEqualTo(string.Empty);
            await Assert.That(stderr).Contains("Failed to fetch Copilot usage: HTTP 500");
            await Assert.That(stderr.Contains(FakeGitHubToken, StringComparison.Ordinal)).IsFalse();
            await Assert.That(stdout.Contains(FakeGitHubToken, StringComparison.Ordinal)).IsFalse();
        }
        finally
        {
            Directory.Delete(home, recursive: true);
            await HostFixture.StopAsync(mock);
        }
    }

    [Test, Timeout(15_000)]
    public async Task NonInteractiveWithoutAnOriginExitsTwo(CancellationToken ct)
    {
        string home = NewHome(DefaultConfig);

        try
        {
            (int exit, string stdout, string stderr) = await RunAsync(
                home,
                server: null,
                ct,
                githubToken: null,
                interactive: false);

            await Assert.That(exit).IsEqualTo(2);
            await Assert.That(stdout).IsEqualTo(string.Empty);
            await Assert.That(stderr).Contains("--github-token");
            await Assert.That(stderr).Contains("GHCP_GITHUB_TOKEN");
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Test, Timeout(15_000)]
    public async Task AValidAccountRoutingIsIgnored(CancellationToken ct)
    {
        const string config =
            """{"accountRouting":{"baseHostname":"base.localhost","defaultAccount":"default"},"editorVersionUrl":"off","editorVersionLocalProbe":false}""";
        (WebApplication mock, TestServer server, _) = await HostFixture.StartMockAsync();
        string home = NewHome(config);

        try
        {
            (int exit, string stdout, _) = await RunAsync(home, server, ct);

            await Assert.That(exit).IsEqualTo(0);
            await Assert.That(stdout).Contains("Copilot Usage (plan: individual)");
        }
        finally
        {
            Directory.Delete(home, recursive: true);
            await HostFixture.StopAsync(mock);
        }
    }

    [Test, Timeout(15_000)]
    public async Task AnInvalidAccountRoutingExitsOne(CancellationToken ct)
    {
        string home = NewHome("""{"accountRouting":42,"editorVersionUrl":"off"}""");

        try
        {
            (int exit, _, string stderr) = await RunAsync(home, server: null, ct);

            await Assert.That(exit).IsEqualTo(1);
            await Assert.That(stderr).Contains("config.json accountRouting is invalid");
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Test, Timeout(15_000)]
    public async Task AConfigGheDomainExitsOne(CancellationToken ct)
    {
        string home = NewHome("""{"gheDomain":"x.ghe.com","editorVersionUrl":"off"}""");

        try
        {
            (int exit, _, string stderr) = await RunAsync(home, server: null, ct);

            await Assert.That(exit).IsEqualTo(1);
            await Assert.That(stderr).Contains("config.json gheDomain needs Goal 0013");
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Test, Timeout(15_000)]
    public async Task AStoredGheAccountExitsOne(CancellationToken ct)
    {
        string home = NewHome(DefaultConfig);

        try
        {
            var environment = EnvironmentFor(home, githubToken: null, interactive: false);
            var services = new ServiceCollection();
            PlatformRegistration.AddGhcpPlatform(services, environment, TimeProvider.System);
            services.AddSingleton<GitHubTokenStore>();
            await using (ServiceProvider provider = services.BuildServiceProvider())
            {
                string appDirectory = provider.GetRequiredService<IAppDataLocation>().GetAppDirectory();
                await provider.GetRequiredService<GitHubTokenStore>().SaveAccountAsync(
                    GitHubTokenStore.CredentialsPath(appDirectory),
                    accountName: null,
                    "ghu_FAKE_ghe_0001",
                    gheDomain: "x.ghe.com",
                    onRepairWarning: null,
                    ct);
            }

            (int exit, _, string stderr) = await RunAsync(home, server: null, ct, githubToken: null);

            await Assert.That(exit).IsEqualTo(1);
            await Assert.That(stderr).Contains("GHE accounts need Goal 0013");
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Test, Timeout(20_000)]
    public async Task DeviceFlowPersistsTheCredential(CancellationToken ct)
    {
        (WebApplication mock, TestServer server, _) = await HostFixture.StartMockAsync();
        string home = NewHome(DefaultConfig);

        try
        {
            (int exit, string stdout, _) = await RunAsync(
                home,
                server,
                ct,
                githubToken: null,
                interactive: true);

            await Assert.That(exit).IsEqualTo(0);
            await Assert.That(stdout).Contains("Copilot Usage (plan: individual)");

            var environment = EnvironmentFor(home, githubToken: null, interactive: true);
            var services = new ServiceCollection();
            PlatformRegistration.AddGhcpPlatform(services, environment, TimeProvider.System);
            services.AddSingleton<GitHubTokenStore>();
            await using ServiceProvider provider = services.BuildServiceProvider();
            string appDirectory = provider.GetRequiredService<IAppDataLocation>().GetAppDirectory();
            GitHubStoredCredential? stored = await provider.GetRequiredService<GitHubTokenStore>().ReadActiveAsync(
                GitHubTokenStore.CredentialsPath(appDirectory),
                onRepairWarning: null,
                ct);

            await Assert.That(stored).IsNotNull();
            await Assert.That(stored!.GitHubToken).IsEqualTo(MockCredentials.DeviceFlowGitHubToken);
        }
        finally
        {
            Directory.Delete(home, recursive: true);
            await HostFixture.StopAsync(mock);
        }
    }

    private static TestHostEnvironment EnvironmentFor(
        string home,
        string? githubToken,
        bool interactive)
    {
        var vars = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["GHCP_HOME"] = home,
            ["GHCP_EDITOR_VERSION_URL"] = "off",
            ["GHCP_GITHUB_BASE_URL"] = "https://github.api.test/",
            ["GHCP_GITHUB_API_BASE_URL"] = "https://github.api.test/",
        };

        if (githubToken is not null)
        {
            vars["GHCP_GITHUB_TOKEN"] = githubToken;
        }

        return new TestHostEnvironment(home, vars, isInteractiveTerminal: interactive);
    }

    private static async Task<(int Exit, string Stdout, string Stderr)> RunAsync(
        string home,
        TestServer? server,
        CancellationToken ct,
        string? githubToken = MockCredentials.GitHubToken,
        bool interactive = false)
    {
        var environment = EnvironmentFor(home, githubToken, interactive);
        using var output = new StringWriter();
        using var error = new StringWriter();

        int exit = await CheckUsageCommand.RunAsync(
            environment,
            TimeProvider.System,
            output,
            error,
            primaryHandlerFactory: server is null ? null : () => new MockBaseGuard(server.CreateHandler()),
            cancellationToken: ct);

        return (exit, output.ToString(), error.ToString());
    }

    private static string NewHome(string config)
    {
        string home = Path.Combine(Path.GetTempPath(), "ghcp-check-usage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(home);
        File.WriteAllText(Path.Combine(home, "config.json"), config, new UTF8Encoding(false));
        return home;
    }
}
