using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.AuthCommand;
using Ghcp.Features.CheckUsageCommand;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubEnterpriseDomain;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Features.StartCommand;
using Ghcp.MockUpstream;
using Ghcp.Platform;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class GheCommandTests
{
    private const string AuthWarningOverride =
        "Dashboard named-account migration is unavailable while a process-wide GitHub token or GHE tenant override is active.";

    [Test]
    public async Task StartGheDomainDerivesUrls(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-ghe-derive");
        try
        {
            var requests = new List<Uri>();
            var hosts = new List<string>();
            DelegateHttpHandler handler = AccountMigrationStartFixture.DeviceFlowHandler(requests);
            TestHostEnvironment environment =
                AccountMigrationStartFixture.Environment(home, interactive: true);

            StartCommandOptions options = AccountMigrationStartFixture.LegacyOptions(gheDomain: "Company.GHE.com") with
            {
                ConfigureSocketsHandler = AccountMigrationStartFixture.RecordAndBlockHosts(hosts),
            };
            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    options,
                    environment,
                    whileBound: null,
                    ct,
                    bootstrapHandler: () => handler);

            await Assert.That(result.ExitCode).IsEqualTo(1);
            await Assert.That(result.BoundUrl).IsNull();
            await Assert.That(requests.Select(r => r.AbsoluteUri)).Contains("https://company.ghe.com/login/device/code");
            await Assert.That(requests.Select(r => r.AbsoluteUri)).Contains("https://company.ghe.com/login/oauth/access_token");
            await Assert.That(requests.Select(r => r.AbsoluteUri)).Contains("https://api.company.ghe.com/user");
            await Assert.That(hosts).Contains("api.company.ghe.com");
            await Assert.That(hosts.Any(h => h == "api.github.com" || h == "api.stored.ghe.com")).IsFalse();
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task StartWithGithubTokenUsesConfigGheDomainOverStoredCredential(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-ghe-config-over-stored");
        try
        {
            await HostStoreFixture.WriteStoredCredentialAsync(
                home, null, MockCredentials.GitHubToken, "stored.ghe.com");
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(
                home,
                """{"gheDomain":"company.ghe.com"}""");
            var hosts = new List<string>();
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home);

            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions(
                        token: MockCredentials.GitHubToken) with
                    {
                        ConfigureSocketsHandler = AccountMigrationStartFixture.RecordAndBlockHosts(hosts),
                    },
                    environment,
                    whileBound: null,
                    ct);

            await Assert.That(result.ExitCode).IsEqualTo(1);
            await Assert.That(hosts).Contains("api.company.ghe.com");
            await Assert.That(hosts.Any(h => h == "api.stored.ghe.com")).IsFalse();
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task StartEmptyFlagClearsConfiguredDomain(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-ghe-clear");
        try
        {
            await HostStoreFixture.WriteStoredCredentialAsync(
                home, null, MockCredentials.GitHubToken, "company.ghe.com");
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(
                home,
                """{"gheDomain":"company.ghe.com"}""");
            var hosts = new List<string>();
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home);

            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions(
                        token: MockCredentials.GitHubToken,
                        gheDomain: string.Empty) with
                    {
                        ConfigureSocketsHandler = AccountMigrationStartFixture.RecordAndBlockHosts(hosts),
                    },
                    environment,
                    whileBound: null,
                    ct);

            await Assert.That(result.ExitCode).IsEqualTo(1);
            await Assert.That(hosts).Contains("api.github.com");
            await Assert.That(hosts.Any(h => h.EndsWith(".ghe.com", StringComparison.Ordinal))).IsFalse();
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task StartDeviceFlowWithConfigGheDomainPersistsCredentialAndConfig(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync(deviceScript: "token");
        string home = HostFixture.NewTempDirectory("ghcp-ghe-start-device");
        try
        {
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(
                home,
                """{"gheDomain":"company.ghe.com","extra":true}""");
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(
                home,
                interactive: true,
                extra: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["GHCP_GITHUB_BASE_URL"] = mock.Url,
                    ["GHCP_GITHUB_API_BASE_URL"] = mock.Url,
                });

            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions(),
                    environment,
                    whileBound: null,
                    ct);

            await Assert.That(result.ExitCode).IsEqualTo(0);
            const string expected =
                "{\n"
                + "  \"gheDomain\": \"company.ghe.com\",\n"
                + "  \"extra\": true,\n"
                + "  \"accountRouting\": {\n"
                + "    \"baseHostname\": \"localhost\",\n"
                + "    \"defaultAccount\": \"default\",\n"
                + "    \"hostnames\": {\n"
                + "      \"default-account.localhost\": \"default\"\n"
                + "    }\n"
                + "  }\n"
                + "}";
            await Assert.That(AccountMigrationStartFixture.ReadConfig(home)).IsEqualTo(expected);
            var snapshot = await AccountMigrationStartFixture.ReadCredentialsAsync(home, ct);
            await Assert.That(snapshot!.Accounts["default"].GheDomain).IsEqualTo("company.ghe.com");
            await Assert.That(snapshot.Accounts["default"].GitHubToken)
                .IsEqualTo(MockCredentials.DeviceFlowGitHubToken);
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task GhePromotesIndividualToEnterpriseAndKeepsBusiness(CancellationToken ct)
    {
        var routing = new AccountRoutingConfig(
            "localhost",
            "a",
            new Dictionary<string, string>(StringComparer.Ordinal) { ["a.localhost"] = "a" });
        var individual = new Dictionary<string, RoutedAccountCredential>(StringComparer.Ordinal)
        {
            ["a"] = new RoutedAccountCredential("a", "ghu_FAKE_a", "company.ghe.com"),
        };
        RoutedAccountStartupInput promoted = RoutedAccountStartup.Prepare(
            routing,
            individual,
            GitHubEnterpriseUrls.PublicApiBaseUrl,
            accountType: "individual",
            gitHubApiBaseUrlOverridden: false);
        RoutedAccountDescriptor promotedDescriptor = promoted.Targets.Single();
        await Assert.That(promotedDescriptor.AccountType).IsEqualTo("enterprise");
        await Assert.That(promotedDescriptor.GitHubApiBaseUrl.AbsoluteUri)
            .IsEqualTo("https://api.company.ghe.com/");

        RoutedAccountStartupInput business = RoutedAccountStartup.Prepare(
            routing,
            individual,
            GitHubEnterpriseUrls.PublicApiBaseUrl,
            accountType: "business",
            gitHubApiBaseUrlOverridden: false);
        await Assert.That(business.Targets.Single().AccountType).IsEqualTo("business");
        await Assert.That(business.Targets.Single().GitHubApiBaseUrl.AbsoluteUri)
            .IsEqualTo("https://api.company.ghe.com/");
    }

    [Test]
    public async Task GithubTokenPlusGheDomainAllowedWithoutRouting(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        string home = HostFixture.NewTempDirectory("ghcp-ghe-flag-token");
        try
        {
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home);

            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions(
                        token: MockCredentials.GitHubToken,
                        apiBase: mock.Url,
                        baseUrl: mock.Url,
                        gheDomain: "company.ghe.com"),
                    environment,
                    whileBound: null,
                    ct);

            await Assert.That(result.ExitCode).IsEqualTo(0);
            await Assert.That(result.BoundUrl).IsNotNull();
            await Assert.That(result.Error.Contains("cannot be used with accountRouting", StringComparison.Ordinal))
                .IsFalse();
            await Assert.That(result.Error).Contains(AuthWarningOverride);
            await Assert.That(File.Exists(Path.Combine(home, "config.json"))).IsFalse();
            await Assert.That(File.Exists(Path.Combine(home, "credentials.json"))).IsFalse();
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task AuthAccountDomainBesideCredential(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-ghe-auth-account");
        try
        {
            var requests = new List<Uri>();
            DelegateHttpHandler handler = AccountMigrationStartFixture.DeviceFlowHandler(requests);
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home);
            using var output = new StringWriter();
            using var error = new StringWriter();

            int exit = await AuthCommand.RunAsync(
                new AuthCommandOptions(
                    Account: "work",
                    ShowToken: false,
                    OpenBrowser: false,
                    GitHubBaseUrl: null,
                    GitHubApiBaseUrl: null,
                    Verbose: false,
                    GheDomain: "Company.GHE.com"),
                environment,
                TimeProvider.System,
                output,
                error,
                primaryHandlerFactory: () => handler,
                configureSocketsHandler: OutboundGuard.Configure,
                cancellationToken: ct);

            await Assert.That(exit).IsEqualTo(0);
            var snapshot = await AccountMigrationStartFixture.ReadCredentialsAsync(home, ct);
            await Assert.That(snapshot!.Accounts["work"].GheDomain).IsEqualTo("company.ghe.com");
            await Assert.That(File.Exists(Path.Combine(home, "config.json"))).IsFalse();
            await Assert.That(requests.Any(r => r.Host == "company.ghe.com")).IsTrue();
            await Assert.That(requests.Any(r => r.Host == "api.company.ghe.com")).IsTrue();
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task AuthWithoutAccountWritesConfigGheDomain(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-ghe-auth-config");
        try
        {
            var requests = new List<Uri>();
            DelegateHttpHandler handler = AccountMigrationStartFixture.DeviceFlowHandler(requests);
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home);
            using var output = new StringWriter();
            using var error = new StringWriter();

            int exit = await AuthCommand.RunAsync(
                new AuthCommandOptions(null, false, false, null, null, false, "Company.GHE.com"),
                environment,
                TimeProvider.System,
                output,
                error,
                primaryHandlerFactory: () => handler,
                configureSocketsHandler: OutboundGuard.Configure,
                cancellationToken: ct);

            await Assert.That(exit).IsEqualTo(0);
            var snapshot = await AccountMigrationStartFixture.ReadCredentialsAsync(home, ct);
            await Assert.That(snapshot!.Accounts["default"].GheDomain).IsEqualTo("company.ghe.com");
            await Assert.That(AccountMigrationStartFixture.ReadConfig(home))
                .IsEqualTo("{\n  \"gheDomain\": \"company.ghe.com\"\n}");
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task AuthWithoutAccountOnAbsentConfigCreatesEmptyObjectWhenNoGhe(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-ghe-auth-empty");
        try
        {
            var requests = new List<Uri>();
            DelegateHttpHandler handler = AccountMigrationStartFixture.DeviceFlowHandler(requests);
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home);
            using var output = new StringWriter();
            using var error = new StringWriter();

            int exit = await AuthCommand.RunAsync(
                new AuthCommandOptions(null, false, false, null, null),
                environment,
                TimeProvider.System,
                output,
                error,
                primaryHandlerFactory: () => handler,
                configureSocketsHandler: OutboundGuard.Configure,
                cancellationToken: ct);

            await Assert.That(exit).IsEqualTo(0);
            var snapshot = await AccountMigrationStartFixture.ReadCredentialsAsync(home, ct);
            await Assert.That(snapshot!.Accounts["default"].GheDomain).IsNull();
            await Assert.That(AccountMigrationStartFixture.ReadConfig(home)).IsEqualTo("{}");
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task AuthWithoutAccountOnMalformedConfigWarnsReaderThenWriterAndReplaces(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-ghe-auth-malformed");
        try
        {
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, "{bad");
            var requests = new List<Uri>();
            DelegateHttpHandler handler = AccountMigrationStartFixture.DeviceFlowHandler(requests);
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home);
            using var output = new StringWriter();
            using var error = new StringWriter();

            int exit = await AuthCommand.RunAsync(
                new AuthCommandOptions(null, false, false, null, null, false, "company.ghe.com"),
                environment,
                TimeProvider.System,
                output,
                error,
                primaryHandlerFactory: () => handler,
                configureSocketsHandler: OutboundGuard.Configure,
                cancellationToken: ct);

            string stderr = error.ToString();
            await Assert.That(exit).IsEqualTo(0);
            await Assert.That(stderr).Contains("ghcp: warning: Failed to parse config.json: ");
            await Assert.That(stderr).Contains(". Using defaults.");
            await Assert.That(stderr).Contains("ghcp: warning: Could not read existing config.json: ");
            await Assert.That(stderr).Contains(". Starting fresh.");
            await Assert.That(AccountMigrationStartFixture.ReadConfig(home))
                .IsEqualTo("{\n  \"gheDomain\": \"company.ghe.com\"\n}");
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task AuthAccountDefaultWritesCredentialOnly(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-ghe-auth-default");
        try
        {
            var requests = new List<Uri>();
            DelegateHttpHandler handler = AccountMigrationStartFixture.DeviceFlowHandler(requests);
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home);
            using var output = new StringWriter();
            using var error = new StringWriter();

            int exit = await AuthCommand.RunAsync(
                new AuthCommandOptions("default", false, false, null, null, false, "company.ghe.com"),
                environment,
                TimeProvider.System,
                output,
                error,
                primaryHandlerFactory: () => handler,
                configureSocketsHandler: OutboundGuard.Configure,
                cancellationToken: ct);

            await Assert.That(exit).IsEqualTo(0);
            var snapshot = await AccountMigrationStartFixture.ReadCredentialsAsync(home, ct);
            await Assert.That(snapshot!.Accounts["default"].GheDomain).IsEqualTo("company.ghe.com");
            await Assert.That(File.Exists(Path.Combine(home, "config.json"))).IsFalse();
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task AuthEmptyClearsStoredDomainAndConfig(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-ghe-auth-clear");
        try
        {
            await HostStoreFixture.WriteStoredCredentialAsync(
                home, null, MockCredentials.GitHubToken, "company.ghe.com");
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(
                home,
                """{"gheDomain":"company.ghe.com","keep":true}""");
            var requests = new List<Uri>();
            DelegateHttpHandler handler = AccountMigrationStartFixture.DeviceFlowHandler(requests);
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home);
            using var output = new StringWriter();
            using var error = new StringWriter();

            int exit = await AuthCommand.RunAsync(
                new AuthCommandOptions(null, false, false, null, null, false, string.Empty),
                environment,
                TimeProvider.System,
                output,
                error,
                primaryHandlerFactory: () => handler,
                configureSocketsHandler: OutboundGuard.Configure,
                cancellationToken: ct);

            await Assert.That(exit).IsEqualTo(0);
            var snapshot = await AccountMigrationStartFixture.ReadCredentialsAsync(home, ct);
            await Assert.That(snapshot!.Accounts["default"].GheDomain).IsNull();
            await Assert.That(AccountMigrationStartFixture.ReadConfig(home))
                .IsEqualTo("{\n  \"keep\": true\n}");
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task CheckUsageCredentialDomainOverConfig(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-ghe-usage-cred");
        try
        {
            await HostStoreFixture.WriteStoredCredentialAsync(
                home, null, "ghu_FAKE_usage_0001", "cred.ghe.com");
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(
                home,
                """{"gheDomain":"config.ghe.com","editorVersionUrl":"off"}""");
            var requests = new List<Uri>();
            DelegateHttpHandler handler = AccountMigrationStartFixture.DeviceFlowHandler(requests);
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home);
            using var output = new StringWriter();
            using var error = new StringWriter();

            int exit = await CheckUsageCommand.RunAsync(
                environment,
                TimeProvider.System,
                output,
                error,
                primaryHandlerFactory: () => handler,
                configureSocketsHandler: OutboundGuard.Configure,
                cancellationToken: ct);

            await Assert.That(exit).IsEqualTo(0).Because(error.ToString());
            await Assert.That(requests.Any(r => r.Host == "api.cred.ghe.com")).IsTrue();
            await Assert.That(requests.Any(r => r.Host == "config.ghe.com" || r.Host == "api.config.ghe.com"))
                .IsFalse();
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task CheckUsageDeviceFlowPersistsCredentialAndConfigGheDomain(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-ghe-usage-device");
        try
        {
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(
                home,
                """{"gheDomain":"company.ghe.com","editorVersionUrl":"off"}""");
            var requests = new List<Uri>();
            DelegateHttpHandler handler = AccountMigrationStartFixture.DeviceFlowHandler(requests);
            TestHostEnvironment environment =
                AccountMigrationStartFixture.Environment(home, interactive: true);
            using var output = new StringWriter();
            using var error = new StringWriter();

            int exit = await CheckUsageCommand.RunAsync(
                environment,
                TimeProvider.System,
                output,
                error,
                primaryHandlerFactory: () => handler,
                configureSocketsHandler: OutboundGuard.Configure,
                cancellationToken: ct);

            await Assert.That(exit).IsEqualTo(0).Because(error.ToString());
            var snapshot = await AccountMigrationStartFixture.ReadCredentialsAsync(home, ct);
            await Assert.That(snapshot!.Accounts["default"].GheDomain).IsEqualTo("company.ghe.com");
            await Assert.That(snapshot.Accounts["default"].GitHubToken)
                .IsEqualTo("ghu_FAKE_ghe_device_0001");
            await Assert.That(AccountMigrationStartFixture.ReadConfig(home)).IsEqualTo(
                "{\n"
                + "  \"gheDomain\": \"company.ghe.com\",\n"
                + "  \"editorVersionUrl\": \"off\"\n"
                + "}");
            await Assert.That(requests.Any(r => r.Host == "company.ghe.com" && r.AbsolutePath == "/login/device/code"))
                .IsTrue();
            await Assert.That(requests.Any(r => r.Host == "company.ghe.com" && r.AbsolutePath == "/login/oauth/access_token"))
                .IsTrue();
            await Assert.That(requests.Any(r => r.Host == "api.company.ghe.com" && r.AbsolutePath == "/user"))
                .IsTrue();
            await Assert.That(requests.Any(r => r.Host == "api.company.ghe.com" && r.AbsolutePath == "/copilot_internal/user"))
                .IsTrue();
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task CheckUsageConfigDomainWithoutCredential(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-ghe-usage-config-only");
        try
        {
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(
                home,
                """{"gheDomain":"company.ghe.com","editorVersionUrl":"off"}""");
            var requests = new List<Uri>();
            DelegateHttpHandler handler = AccountMigrationStartFixture.DeviceFlowHandler(requests);
            TestHostEnvironment environment =
                AccountMigrationStartFixture.Environment(home, interactive: true);
            using var output = new StringWriter();
            using var error = new StringWriter();

            int exit = await CheckUsageCommand.RunAsync(
                environment,
                TimeProvider.System,
                output,
                error,
                primaryHandlerFactory: () => handler,
                configureSocketsHandler: OutboundGuard.Configure,
                cancellationToken: ct);

            await Assert.That(exit).IsEqualTo(0).Because(error.ToString());
            await Assert.That(requests).IsNotEmpty();
            await Assert.That(requests.All(r => r.Host == "company.ghe.com" || r.Host == "api.company.ghe.com"))
                .IsTrue();
            await Assert.That(AccountMigrationStartFixture.HasAccountRouting(home)).IsFalse();
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task LegacyCredentialWithoutGheDomainPlusConfigGheDomainGivesPublicGithub(CancellationToken ct)
    {
        string authHome = HostFixture.NewTempDirectory("ghcp-ghe-legacy-auth");
        string usageHome = HostFixture.NewTempDirectory("ghcp-ghe-legacy-usage");
        string startHome = HostFixture.NewTempDirectory("ghcp-ghe-legacy-start");
        try
        {
            const string config =
                """{"gheDomain":"company.ghe.com","editorVersionUrl":"off"}""";

            await HostStoreFixture.WriteStoredCredentialAsync(authHome, MockCredentials.GitHubToken);
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(authHome, config);
            var authRequests = new List<Uri>();
            DelegateHttpHandler authHandler = AccountMigrationStartFixture.DeviceFlowHandler(authRequests);
            using (var output = new StringWriter())
            using (var error = new StringWriter())
            {
                int exit = await AuthCommand.RunAsync(
                    new AuthCommandOptions(null, false, false, null, null),
                    AccountMigrationStartFixture.Environment(authHome),
                    TimeProvider.System,
                    output,
                    error,
                    primaryHandlerFactory: () => authHandler,
                    configureSocketsHandler: OutboundGuard.Configure,
                    cancellationToken: ct);
                await Assert.That(exit).IsEqualTo(0).Because(error.ToString());
            }

            await Assert.That(authRequests.Any(r => r.Host == "github.com" || r.Host == "api.github.com"))
                .IsTrue();
            await Assert.That(authRequests.Any(r => r.Host.EndsWith(".ghe.com", StringComparison.Ordinal)))
                .IsFalse();
            var authSnapshot = await AccountMigrationStartFixture.ReadCredentialsAsync(authHome, ct);
            await Assert.That(authSnapshot!.Accounts["default"].GheDomain).IsNull();

            await HostStoreFixture.WriteStoredCredentialAsync(usageHome, MockCredentials.GitHubToken);
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(usageHome, config);
            var usageRequests = new List<Uri>();
            DelegateHttpHandler usageHandler = AccountMigrationStartFixture.DeviceFlowHandler(usageRequests);
            using (var output = new StringWriter())
            using (var error = new StringWriter())
            {
                int exit = await CheckUsageCommand.RunAsync(
                    AccountMigrationStartFixture.Environment(usageHome),
                    TimeProvider.System,
                    output,
                    error,
                    primaryHandlerFactory: () => usageHandler,
                    configureSocketsHandler: OutboundGuard.Configure,
                    cancellationToken: ct);
                await Assert.That(exit).IsEqualTo(0).Because(error.ToString());
            }

            await Assert.That(usageRequests.Any(r => r.Host == "api.github.com")).IsTrue();
            await Assert.That(usageRequests.Any(r => r.Host.EndsWith(".ghe.com", StringComparison.Ordinal)))
                .IsFalse();

            await HostStoreFixture.WriteStoredCredentialAsync(startHome, MockCredentials.GitHubToken);
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(startHome, config);
            var hosts = new List<string>();
            AccountMigrationStartFixture.StartRunResult startResult =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions() with
                    {
                        ConfigureSocketsHandler = AccountMigrationStartFixture.RecordAndBlockHosts(hosts),
                    },
                    AccountMigrationStartFixture.Environment(startHome),
                    whileBound: null,
                    ct);
            await Assert.That(startResult.ExitCode).IsEqualTo(1);
            await Assert.That(hosts).Contains("api.github.com");
            await Assert.That(hosts.Any(h => h.EndsWith(".ghe.com", StringComparison.Ordinal))).IsFalse();
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(authHome);
            AccountMigrationStartFixture.DeleteDirectory(usageHome);
            AccountMigrationStartFixture.DeleteDirectory(startHome);
        }
    }

    [Test]
    public async Task InvalidGheDomainFlagExitsTwoAndWritesNothing(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-ghe-invalid-flag");
        try
        {
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home);
            foreach (string[] args in new[]
            {
                new[] { "start", "--ghe-domain", "bad host" },
                new[] { "start", "--ghe", "bad host" },
                new[] { "auth", "--ghe-domain", "bad host" },
                new[] { "auth", "--ghe", "bad host" },
            })
            {
                using var output = new StringWriter();
                using var error = new StringWriter();
                int exit = await Ghcp.Hosting.GhcpCli.InvokeAsync(
                    args,
                    output,
                    error,
                    environment,
                    OutboundGuard.Configure);
                await Assert.That(exit).IsEqualTo(2);
                await Assert.That(error.ToString().ReplaceLineEndings("\n"))
                    .IsEqualTo("ghcp: Invalid GHE domain: bad host\n");
                await Assert.That(output.ToString()).IsEmpty();
                await Assert.That(File.Exists(Path.Combine(home, "credentials.json"))).IsFalse();
                await Assert.That(File.Exists(Path.Combine(home, "config.json"))).IsFalse();
            }
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task InvalidConfigGheDomainExitsOneForStartAuthCheckUsage(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-ghe-invalid-config");
        try
        {
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(
                home,
                """{"gheDomain":"x.com","editorVersionUrl":"off"}""");
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home);
            foreach (string[] args in new[]
            {
                new[] { "start" },
                new[] { "auth", "--account", "work" },
                new[] { "check-usage" },
            })
            {
                using var output = new StringWriter();
                using var error = new StringWriter();
                int exit = await Ghcp.Hosting.GhcpCli.InvokeAsync(
                    args,
                    output,
                    error,
                    environment,
                    OutboundGuard.Configure);
                await Assert.That(exit).IsEqualTo(1).Because(string.Join(' ', args));
                await Assert.That(error.ToString().ReplaceLineEndings("\n"))
                    .IsEqualTo("ghcp: GHE domain must end with .ghe.com (got \"x.com\")\n");
                await Assert.That(File.Exists(Path.Combine(home, "credentials.json"))).IsFalse();
            }
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task StartStoredDomainChangeReauthenticatesWithWarning(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync(deviceScript: "token");
        string home = HostFixture.NewTempDirectory("ghcp-ghe-reauth");
        try
        {
            await HostStoreFixture.WriteStoredCredentialAsync(
                home, null, MockCredentials.GitHubToken, "old.ghe.com");
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home, interactive: true);

            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions(
                        apiBase: mock.Url,
                        baseUrl: mock.Url,
                        gheDomain: "new.ghe.com"),
                    environment,
                    whileBound: null,
                    ct);

            await Assert.That(result.ExitCode).IsEqualTo(0);
            await Assert.That(result.Error).Contains(
                "ghcp: warning: GHE domain changed — cached token is for a different GitHub instance. Re-authenticating...");
            var snapshot = await AccountMigrationStartFixture.ReadCredentialsAsync(home, ct);
            await Assert.That(snapshot!.Accounts["default"].GheDomain).IsEqualTo("new.ghe.com");
            await Assert.That(snapshot.Accounts["default"].GitHubToken)
                .IsEqualTo(MockCredentials.DeviceFlowGitHubToken);
            await Assert.That(AccountMigrationStartFixture.ReadConfig(home))
                .IsEqualTo("{\n  \"gheDomain\": \"new.ghe.com\"\n}");
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task StartStoredDomainChangeReauthPersistsNewDomainNoSecondReauth(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync(deviceScript: "token");
        string home = HostFixture.NewTempDirectory("ghcp-ghe-reauth-second");
        try
        {
            await HostStoreFixture.WriteStoredCredentialAsync(
                home, null, MockCredentials.GitHubToken, "old.ghe.com");
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home, interactive: true);
            StartCommandOptions options = AccountMigrationStartFixture.LegacyOptions(
                apiBase: mock.Url,
                baseUrl: mock.Url,
                gheDomain: "new.ghe.com");

            AccountMigrationStartFixture.StartRunResult first =
                await AccountMigrationStartFixture.StartAsync(options, environment, whileBound: null, ct);
            await Assert.That(first.ExitCode).IsEqualTo(0);
            int deviceCodesAfterFirst = mock.Control.GetPathCount(MockEndpointMap.DeviceCodePath);
            await Assert.That(deviceCodesAfterFirst).IsGreaterThanOrEqualTo(1);

            AccountMigrationStartFixture.StartRunResult second =
                await AccountMigrationStartFixture.StartAsync(options, environment, whileBound: null, ct);
            await Assert.That(second.ExitCode).IsEqualTo(0);
            await Assert.That(second.Error.Contains("GHE domain changed", StringComparison.Ordinal)).IsFalse();
            await Assert.That(mock.Control.GetPathCount(MockEndpointMap.DeviceCodePath))
                .IsEqualTo(deviceCodesAfterFirst);
            var snapshot = await AccountMigrationStartFixture.ReadCredentialsAsync(home, ct);
            await Assert.That(snapshot!.Accounts["default"].GheDomain).IsEqualTo("new.ghe.com");
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task NonInteractiveStoredDomainChangeExitsTwo(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-ghe-reauth-noninteractive");
        try
        {
            await HostStoreFixture.WriteStoredCredentialAsync(
                home, null, MockCredentials.GitHubToken, "old.ghe.com");
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home);
            using var output = new StringWriter();
            using var error = new StringWriter();

            int exit = await Ghcp.Hosting.GhcpCli.InvokeAsync(
                ["start", "--ghe-domain", "new.ghe.com"],
                output,
                error,
                environment,
                OutboundGuard.Configure);

            string stderr = error.ToString();
            await Assert.That(exit).IsEqualTo(2);
            await Assert.That(stderr).Contains(
                "ghcp: warning: GHE domain changed — cached token is for a different GitHub instance. Re-authenticating...");
            await Assert.That(stderr).Contains("no GitHub token");
            await Assert.That(File.Exists(Path.Combine(home, "config.json"))).IsFalse();
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task RoutedAccountUsesCredentialDomainAndIgnoresConfigGheDomain(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-ghe-routed-domain");
        try
        {
            const string config =
                """{"accountRouting":{"baseHostname":"localhost","defaultAccount":"a","hostnames":{"a.localhost":"a"}},"gheDomain":"not-a-ghe-domain","editorVersionUrl":"off"}""";
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, config);
            await HostStoreFixture.WriteStoredCredentialAsync(
                home, "a", "ghu_FAKE_routed_0001", "company.ghe.com");
            var hosts = new List<string>();
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home);

            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions() with
                    {
                        ConfigureSocketsHandler = AccountMigrationStartFixture.RecordAndBlockHosts(hosts),
                    },
                    environment,
                    whileBound: null,
                    ct);

            await Assert.That(result.ExitCode).IsEqualTo(1);
            await Assert.That(result.Error.Contains("GHE domain must end", StringComparison.Ordinal)).IsFalse();
            await Assert.That(hosts).Contains("api.company.ghe.com");
            await Assert.That(AccountMigrationStartFixture.ReadConfig(home)).IsEqualTo(config);
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task RoutedInvalidCredentialDomainFailsStart(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-ghe-routed-invalid");
        try
        {
            const string config =
                """{"accountRouting":{"baseHostname":"localhost","defaultAccount":"a","hostnames":{"a.localhost":"a"}},"editorVersionUrl":"off"}""";
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, config);
            await HostStoreFixture.WriteStoredCredentialAsync(
                home, "a", "ghu_FAKE_routed_0001", "x.com");
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home);

            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions(),
                    environment,
                    whileBound: null,
                    ct);

            await Assert.That(result.ExitCode).IsEqualTo(1);
            await Assert.That(result.BoundUrl).IsNull();
            await Assert.That(result.Error).Contains("ghcp: GHE domain must end with .ghe.com (got \"x.com\")");
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }
}
