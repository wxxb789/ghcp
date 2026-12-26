using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.AccountRegistry;
using Ghcp.MockUpstream;
using Ghcp.Platform;

namespace Ghcp.HostTests;

[Timeout(10_000)]
public sealed class AccountMigrationStartTests
{
    private static readonly string[] MigratedHosts = ["127.0.0.1", "localhost", "default-account.localhost"];

    private const string RoutingDefault =
        "{\n"
        + "  \"keep\": true,\n"
        + "  \"accountRouting\": {\n"
        + "    \"baseHostname\": \"localhost\",\n"
        + "    \"defaultAccount\": \"default\",\n"
        + "    \"hostnames\": {\n"
        + "      \"default-account.localhost\": \"default\"\n"
        + "    }\n"
        + "  }\n"
        + "}";

    private static Dictionary<string, string> MockBaseUrls(HostMockServer mock) =>
        new(StringComparer.Ordinal)
        {
            ["GHCP_GITHUB_BASE_URL"] = mock.Url,
            ["GHCP_GITHUB_API_BASE_URL"] = mock.Url,
        };

    private static string RoutingFor(bool keepBool, string keepValue, string account) =>
        "{\n"
        + $"  \"keep\": {keepValue},\n"
        + "  \"accountRouting\": {\n"
        + "    \"baseHostname\": \"localhost\",\n"
        + $"    \"defaultAccount\": \"{account}\",\n"
        + "    \"hostnames\": {\n"
        + $"      \"default-account.localhost\": \"{account}\"\n"
        + "    }\n"
        + "  }\n"
        + "}";

    [Test]
    public async Task SingleAccountMigratesAndWritesAccountRouting(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        string home = HostFixture.NewTempDirectory("ghcp-migrate");
        try
        {
            await HostStoreFixture.WriteStoredCredentialAsync(home, MockCredentials.GitHubToken);
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, """{"keep":true}""");
            byte[] credentialsBefore = await File.ReadAllBytesAsync(
                Path.Combine(home, "credentials.json"), ct);
            TestHostEnvironment environment =
                AccountMigrationStartFixture.Environment(home, extra: MockBaseUrls(mock));

            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions(),
                    environment,
                    whileBound: null,
                    ct);

            await Assert.That(result.ExitCode).IsEqualTo(0);
            await Assert.That(result.BoundUrl).IsNotNull();
            await Assert.That(result.BoundUrl!.StartsWith("http://localhost:", StringComparison.Ordinal)).IsTrue();
            await Assert.That(AccountMigrationStartFixture.ReadConfig(home)).IsEqualTo(RoutingDefault);
            await Assert.That(File.Exists(AccountMigrationStartFixture.JournalPath(home))).IsFalse();
            byte[] credentialsAfter = await File.ReadAllBytesAsync(
                Path.Combine(home, "credentials.json"), ct);
            await Assert.That(credentialsAfter.SequenceEqual(credentialsBefore)).IsTrue();
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task PreservesOtherConfigKeysAndCredentialBytes(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        string home = HostFixture.NewTempDirectory("ghcp-migrate-preserve");
        try
        {
            await HostStoreFixture.WriteStoredCredentialAsync(home, MockCredentials.GitHubToken);
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(
                home,
                """{"custom":{"z":1},"smallModel":"x"}""");
            byte[] credentialsBefore = await File.ReadAllBytesAsync(
                Path.Combine(home, "credentials.json"), ct);
            TestHostEnvironment environment =
                AccountMigrationStartFixture.Environment(home, extra: MockBaseUrls(mock));

            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions(),
                    environment,
                    whileBound: null,
                    ct);

            await Assert.That(result.ExitCode).IsEqualTo(0);
            const string expected =
                "{\n"
                + "  \"custom\": {\"z\":1},\n"
                + "  \"smallModel\": \"x\",\n"
                + "  \"accountRouting\": {\n"
                + "    \"baseHostname\": \"localhost\",\n"
                + "    \"defaultAccount\": \"default\",\n"
                + "    \"hostnames\": {\n"
                + "      \"default-account.localhost\": \"default\"\n"
                + "    }\n"
                + "  }\n"
                + "}";
            await Assert.That(AccountMigrationStartFixture.ReadConfig(home)).IsEqualTo(expected);
            byte[] credentialsAfter = await File.ReadAllBytesAsync(
                Path.Combine(home, "credentials.json"), ct);
            await Assert.That(credentialsAfter.SequenceEqual(credentialsBefore)).IsTrue();
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task UsesActiveAccountNameAndCredentialGheDomain(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        string home = HostFixture.NewTempDirectory("ghcp-migrate-work");
        try
        {
            await HostStoreFixture.WriteStoredCredentialAsync(
                home, "work", MockCredentials.GitHubToken, "company.ghe.com");
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(
                home,
                """{"gheDomain":"not-a-ghe-domain"}""");
            TestHostEnvironment environment =
                AccountMigrationStartFixture.Environment(home, extra: MockBaseUrls(mock));

            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions(),
                    environment,
                    whileBound: null,
                    ct);

            await Assert.That(result.ExitCode).IsEqualTo(0);
            const string expected =
                "{\n"
                + "  \"gheDomain\": \"not-a-ghe-domain\",\n"
                + "  \"accountRouting\": {\n"
                + "    \"baseHostname\": \"localhost\",\n"
                + "    \"defaultAccount\": \"work\",\n"
                + "    \"hostnames\": {\n"
                + "      \"default-account.localhost\": \"work\"\n"
                + "    }\n"
                + "  }\n"
                + "}";
            await Assert.That(AccountMigrationStartFixture.ReadConfig(home)).IsEqualTo(expected);
            var snapshot = await AccountMigrationStartFixture.ReadCredentialsAsync(home, ct);
            await Assert.That(snapshot!.ActiveAccount).IsEqualTo("work");
            await Assert.That(snapshot.Accounts["work"].GheDomain).IsEqualTo("company.ghe.com");
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task DeviceFlowThenMigrationWritesDefaultRouting(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync(deviceScript: "token");
        string home = HostFixture.NewTempDirectory("ghcp-migrate-device");
        try
        {
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, """{"editorVersionUrl":"off"}""");
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(
                home,
                interactive: true,
                extra: MockBaseUrls(mock));

            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions(),
                    environment,
                    whileBound: null,
                    ct);

            await Assert.That(result.ExitCode).IsEqualTo(0);
            const string expected =
                "{\n"
                + "  \"editorVersionUrl\": \"off\",\n"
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
            await Assert.That(snapshot!.ActiveAccount).IsEqualTo("default");
            await Assert.That(snapshot.Accounts["default"].GitHubToken)
                .IsEqualTo(MockCredentials.DeviceFlowGitHubToken);
            await Assert.That(snapshot.Accounts["default"].GheDomain).IsNull();
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task MultiAccountWarnsAndStaysLegacy(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        string home = HostFixture.NewTempDirectory("ghcp-migrate-multi");
        try
        {
            await HostStoreFixture.WriteStoredCredentialAsync(home, "a", MockCredentials.GitHubToken, null);
            await HostStoreFixture.WriteStoredCredentialAsync(home, "b", "ghu_FAKE_b_0001", null);
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, """{"keep":true}""");
            TestHostEnvironment environment =
                AccountMigrationStartFixture.Environment(home, extra: MockBaseUrls(mock));

            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions(),
                    environment,
                    whileBound: null,
                    ct);

            await Assert.That(result.ExitCode).IsEqualTo(0);
            await Assert.That(result.Error).Contains(
                "ghcp: warning: " + LegacyAccountMigration.MultipleAccountsWarning);
            await Assert.That(AccountMigrationStartFixture.ReadConfig(home)).IsEqualTo("""{"keep":true}""");
            await Assert.That(AccountMigrationStartFixture.HasAccountRouting(home)).IsFalse();
            await Assert.That(File.Exists(AccountMigrationStartFixture.JournalPath(home))).IsFalse();
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task IncompatibleNameWarnsAndStaysLegacy(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync(acceptedGitHubToken: "ghu_FAKE_STORED_0001");
        string home = HostFixture.NewTempDirectory("ghcp-migrate-name");
        try
        {
            string credentialsJson = CreateRawCredentials("bad name", "ghu_FAKE_STORED_0001");
            await File.WriteAllTextAsync(Path.Combine(home, "credentials.json"), credentialsJson, ct);
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, """{"keep":true}""");
            byte[] credentialsBefore = await File.ReadAllBytesAsync(
                Path.Combine(home, "credentials.json"), ct);
            TestHostEnvironment environment =
                AccountMigrationStartFixture.Environment(home, extra: MockBaseUrls(mock));

            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions(),
                    environment,
                    whileBound: null,
                    ct);

            await Assert.That(result.ExitCode).IsEqualTo(0);
            await Assert.That(result.Error).Contains(
                "ghcp: warning: " + LegacyAccountMigration.IncompatibleNameWarning);
            await Assert.That(AccountMigrationStartFixture.ReadConfig(home)).IsEqualTo("""{"keep":true}""");
            await Assert.That(AccountMigrationStartFixture.HasAccountRouting(home)).IsFalse();
            byte[] credentialsAfter = await File.ReadAllBytesAsync(
                Path.Combine(home, "credentials.json"), ct);
            await Assert.That(credentialsAfter.SequenceEqual(credentialsBefore)).IsTrue();
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task GithubTokenFlagSkipsMigrationWithWarning(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        string home = HostFixture.NewTempDirectory("ghcp-migrate-flag");
        try
        {
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, """{"keep":1}""");
            TestHostEnvironment environment =
                AccountMigrationStartFixture.Environment(home, extra: MockBaseUrls(mock));

            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions(
                        token: MockCredentials.GitHubToken,
                        apiBase: mock.Url,
                        baseUrl: mock.Url),
                    environment,
                    whileBound: null,
                    ct);

            await Assert.That(result.ExitCode).IsEqualTo(0);
            await Assert.That(result.Error).Contains(
                "ghcp: warning: " + LegacyAccountMigration.OverrideWarning);
            await Assert.That(AccountMigrationStartFixture.ReadConfig(home)).IsEqualTo("""{"keep":1}""");
            await Assert.That(File.Exists(Path.Combine(home, "credentials.json"))).IsFalse();
            await Assert.That(File.Exists(AccountMigrationStartFixture.JournalPath(home))).IsFalse();
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task GithubTokenEnvSkipsMigrationWithWarning(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        string home = HostFixture.NewTempDirectory("ghcp-migrate-env");
        try
        {
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, """{"keep":1}""");
            Dictionary<string, string> envVars = MockBaseUrls(mock);
            envVars["GHCP_GITHUB_TOKEN"] = MockCredentials.GitHubToken;
            TestHostEnvironment environment =
                AccountMigrationStartFixture.Environment(home, extra: envVars);

            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions(),
                    environment,
                    whileBound: null,
                    ct);

            await Assert.That(result.ExitCode).IsEqualTo(0);
            await Assert.That(result.Error).Contains(
                "ghcp: warning: " + LegacyAccountMigration.OverrideWarning);
            await Assert.That(AccountMigrationStartFixture.ReadConfig(home)).IsEqualTo("""{"keep":1}""");
            await Assert.That(File.Exists(AccountMigrationStartFixture.JournalPath(home))).IsFalse();
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task GheFlagSkipsMigrationWithWarningIncludingEmpty(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-migrate-ghe-flag");
        try
        {
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, """{"keep":1}""");
            foreach (string value in new[] { "company.ghe.com", string.Empty })
            {
                TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home);
                AccountMigrationStartFixture.StartRunResult result =
                    await AccountMigrationStartFixture.StartAsync(
                        AccountMigrationStartFixture.LegacyOptions(gheDomain: value),
                        environment,
                        whileBound: null,
                        ct);

                await Assert.That(result.ExitCode).IsEqualTo(2);
                await Assert.That(result.BoundUrl).IsNull();
                await Assert.That(result.Error).Contains(
                    "ghcp: warning: " + LegacyAccountMigration.OverrideWarning);
                await Assert.That(AccountMigrationStartFixture.ReadConfig(home)).IsEqualTo("""{"keep":1}""");
                await Assert.That(AccountMigrationStartFixture.HasAccountRouting(home)).IsFalse();
            }
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task EmptyOrWhitespaceGithubTokenDoesNotSkipMigration(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        string home = HostFixture.NewTempDirectory("ghcp-migrate-blank-token");
        try
        {
            await HostStoreFixture.WriteStoredCredentialAsync(home, MockCredentials.GitHubToken);
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, """{"keep":true}""");
            Dictionary<string, string> envVars = MockBaseUrls(mock);
            envVars["GHCP_GITHUB_TOKEN"] = "  ";
            TestHostEnvironment environment =
                AccountMigrationStartFixture.Environment(home, extra: envVars);

            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions(token: "   "),
                    environment,
                    whileBound: null,
                    ct);

            await Assert.That(result.ExitCode).IsEqualTo(0);
            await Assert.That(result.Error.Contains(LegacyAccountMigration.OverrideWarning, StringComparison.Ordinal))
                .IsFalse();
            await Assert.That(AccountMigrationStartFixture.ReadConfig(home)).IsEqualTo(RoutingDefault);
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task MigrationPersistenceFailureExitsOneAndRollsBack(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        string home = HostFixture.NewTempDirectory("ghcp-migrate-fail");
        try
        {
            await HostStoreFixture.WriteStoredCredentialAsync(home, MockCredentials.GitHubToken);
            const string originalConfig = """{"keep":true}""";
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, originalConfig);
            byte[] credentialsBefore = await File.ReadAllBytesAsync(
                Path.Combine(home, "credentials.json"), ct);
            var store = new FailingConfigStore(failFirstConfigWrite: true);
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(
                home,
                extra: MockBaseUrls(mock));

            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions(),
                    environment,
                    whileBound: null,
                    ct,
                    storeOverride: store);

            await Assert.That(result.ExitCode).IsEqualTo(1);
            await Assert.That(result.BoundUrl).IsNull();
            await Assert.That(result.Error).Contains("ghcp: Could not enable named-account routing.");
            await Assert.That(AccountMigrationStartFixture.ReadConfig(home)).IsEqualTo(originalConfig);
            await Assert.That(File.Exists(AccountMigrationStartFixture.JournalPath(home))).IsFalse();
            byte[] credentialsAfter = await File.ReadAllBytesAsync(
                Path.Combine(home, "credentials.json"), ct);
            await Assert.That(credentialsAfter.SequenceEqual(credentialsBefore)).IsTrue();
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task StartupRecoversUnfinishedJournalBeforeConfig(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        string home = HostFixture.NewTempDirectory("ghcp-migrate-recover-v1");
        try
        {
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, """{"accountRouting":42}""");
            string credentialsJson = CreateRawCredentials("default", MockCredentials.GitHubToken);
            await WriteJournalAsync(home, version: 1, ownerPid: 0, ownerToken: null,
                configContent: """{"keep":3}""",
                credentialsExists: true,
                credentialsContent: credentialsJson);

            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(
                home,
                extra: MockBaseUrls(mock));

            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions(),
                    environment,
                    whileBound: null,
                    ct);

            await Assert.That(result.ExitCode).IsEqualTo(0);
            await Assert.That(result.BoundUrl).IsNotNull();
            const string expected =
                "{\n"
                + "  \"keep\": 3,\n"
                + "  \"accountRouting\": {\n"
                + "    \"baseHostname\": \"localhost\",\n"
                + "    \"defaultAccount\": \"default\",\n"
                + "    \"hostnames\": {\n"
                + "      \"default-account.localhost\": \"default\"\n"
                + "    }\n"
                + "  }\n"
                + "}";
            await Assert.That(AccountMigrationStartFixture.ReadConfig(home)).IsEqualTo(expected);
            await Assert.That(File.Exists(AccountMigrationStartFixture.JournalPath(home))).IsFalse();
            var snapshot = await AccountMigrationStartFixture.ReadCredentialsAsync(home, ct);
            await Assert.That(snapshot!.Accounts["default"].GitHubToken).IsEqualTo(MockCredentials.GitHubToken);
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task RefusesLiveOwnerJournal(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-migrate-live");
        try
        {
            await HostStoreFixture.WriteStoredCredentialAsync(home, MockCredentials.GitHubToken);
            const string configJson = """{"keep":true}""";
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, configJson);
            string journalPath = AccountMigrationStartFixture.JournalPath(home);
            await WriteJournalAsync(home, version: 2, ownerPid: Environment.ProcessId, ownerToken: "live-token",
                configContent: configJson,
                credentialsExists: false,
                credentialsContent: null);
            byte[] journalBefore = await File.ReadAllBytesAsync(journalPath, ct);
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home);

            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions(),
                    environment,
                    whileBound: null,
                    ct);

            await Assert.That(result.ExitCode).IsEqualTo(1);
            await Assert.That(result.BoundUrl).IsNull();
            await Assert.That(result.Error).Contains(
                $"ghcp: Cannot recover account management transaction at {journalPath} because it is owned by live process {Environment.ProcessId}. Managed files and journal were left unchanged.");
            await Assert.That(AccountMigrationStartFixture.ReadConfig(home)).IsEqualTo(configJson);
            byte[] journalAfter = await File.ReadAllBytesAsync(journalPath, ct);
            await Assert.That(journalAfter.SequenceEqual(journalBefore)).IsTrue();
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task RecoversDeadOwnerJournalThenMigrates(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        string home = HostFixture.NewTempDirectory("ghcp-migrate-dead");
        try
        {
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, """{"stale":true}""");
            string credentialsJson = CreateRawCredentials("default", MockCredentials.GitHubToken);
            await WriteJournalAsync(home, version: 2, ownerPid: 999999, ownerToken: "dead-token",
                configContent: """{"keep":2}""",
                credentialsExists: true,
                credentialsContent: credentialsJson);
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(
                home,
                extra: MockBaseUrls(mock));

            AccountMigrationStartFixture.StartRunResult result =
                await AccountMigrationStartFixture.StartAsync(
                    AccountMigrationStartFixture.LegacyOptions(),
                    environment,
                    whileBound: null,
                    ct,
                    livenessOverride: new ExitedLiveness());

            await Assert.That(result.ExitCode).IsEqualTo(0);
            await Assert.That(result.BoundUrl).IsNotNull();
            const string expected =
                "{\n"
                + "  \"keep\": 2,\n"
                + "  \"accountRouting\": {\n"
                + "    \"baseHostname\": \"localhost\",\n"
                + "    \"defaultAccount\": \"default\",\n"
                + "    \"hostnames\": {\n"
                + "      \"default-account.localhost\": \"default\"\n"
                + "    }\n"
                + "  }\n"
                + "}";
            await Assert.That(AccountMigrationStartFixture.ReadConfig(home)).IsEqualTo(expected);
            await Assert.That(File.Exists(AccountMigrationStartFixture.JournalPath(home))).IsFalse();
            var snapshot = await AccountMigrationStartFixture.ReadCredentialsAsync(home, ct);
            await Assert.That(snapshot!.Accounts["default"].GitHubToken).IsEqualTo(MockCredentials.GitHubToken);
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task MigratedSingleAccountServesLoopbackBaseDedicated(CancellationToken ct)
    {
        await using HostMockServer mock = await HostMockServer.StartAsync();
        string home = HostFixture.NewTempDirectory("ghcp-migrate-serve");
        try
        {
            await HostStoreFixture.WriteStoredCredentialAsync(home, MockCredentials.GitHubToken);
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, """{"keep":true}""");
            TestHostEnvironment environment = AccountMigrationStartFixture.Environment(
                home,
                extra: MockBaseUrls(mock));

            await AccountMigrationStartFixture.StartAsync(
                AccountMigrationStartFixture.LegacyOptions(),
                environment,
                whileBound: async url =>
                {
                    await Assert.That(url.StartsWith("http://localhost:", StringComparison.Ordinal)).IsTrue();
                    using var handler = new SocketsHttpHandler { UseProxy = false };
                    using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
                    foreach (string host in MigratedHosts)
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Get, url + "/models");
                        request.Headers.TryAddWithoutValidation("Host", host);
                        using HttpResponseMessage response = await client.SendAsync(request, ct);
                        await Assert.That((int)response.StatusCode).IsEqualTo(200).Because(host);
                    }

                    await Assert.That(mock.Control.GetPathCount(MockEndpointMap.ModelsPath)).IsGreaterThanOrEqualTo(1);
                    int modelsBeforeUnknown = mock.Control.GetPathCount(MockEndpointMap.ModelsPath);
                    using var unknownRequest = new HttpRequestMessage(HttpMethod.Get, url + "/models");
                    unknownRequest.Headers.TryAddWithoutValidation("Host", "unknown.localhost");
                    using HttpResponseMessage unknown = await client.SendAsync(unknownRequest, ct);
                    string body = await unknown.Content.ReadAsStringAsync(ct);
                    await Assert.That((int)unknown.StatusCode).IsEqualTo(421);
                    await Assert.That(body).IsEqualTo(
                        "{\"error\":{\"message\":\"No account is configured for hostname \\\"unknown.localhost\\\".\",\"type\":\"invalid_request_error\"}}");
                    await Assert.That(mock.Control.GetPathCount(MockEndpointMap.ModelsPath))
                        .IsEqualTo(modelsBeforeUnknown);
                },
                ct);

            await Assert.That(AccountMigrationStartFixture.ReadConfig(home)).IsEqualTo(RoutingDefault);
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    [Test]
    public async Task RoutingPlusGheFlagIsRejectedWithGhcProxyMessage(CancellationToken ct)
    {
        string home = HostFixture.NewTempDirectory("ghcp-migrate-routing-ghe");
        try
        {
            const string config =
                """{"accountRouting":{"baseHostname":"localhost","defaultAccount":"a","hostnames":{"a.localhost":"a"}}}""";
            await HostStoreFixture.WriteOwnerOnlyConfigAsync(home, config);
            foreach (string value in new[] { "company.ghe.com", string.Empty, "bad host" })
            {
                TestHostEnvironment environment = AccountMigrationStartFixture.Environment(home);
                using var output = new StringWriter();
                using var error = new StringWriter();
                int exit = await Ghcp.Hosting.GhcpCli.InvokeAsync(
                    ["start", "--ghe-domain", value],
                    output,
                    error,
                    environment,
                    OutboundGuard.Configure);

                await Assert.That(exit).IsEqualTo(1);
                await Assert.That(error.ToString().ReplaceLineEndings("\n")).IsEqualTo(
                    "ghcp: --ghe-domain cannot be used with accountRouting; configure the tenant on each named credential.\n");
                await Assert.That(File.Exists(AccountMigrationStartFixture.JournalPath(home))).IsFalse();
                await Assert.That(AccountMigrationStartFixture.ReadConfig(home)).IsEqualTo(config);
            }
        }
        finally
        {
            AccountMigrationStartFixture.DeleteDirectory(home);
        }
    }

    private static string CreateRawCredentials(string account, string token)
    {
        var accounts = new JsonObject
        {
            [account] = new JsonObject
            {
                ["githubToken"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(token)),
            },
        };
        var root = new JsonObject
        {
            ["version"] = 1,
            ["activeAccount"] = account,
            ["accounts"] = accounts,
        };
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static async Task WriteJournalAsync(
        string home,
        int version,
        int ownerPid,
        string? ownerToken,
        string configContent,
        bool credentialsExists,
        string? credentialsContent)
    {
        var configSnapshot = new JsonObject
        {
            ["exists"] = true,
            ["content"] = configContent,
        };
        var credentialsSnapshot = credentialsExists
            ? new JsonObject { ["exists"] = true, ["content"] = credentialsContent }
            : new JsonObject { ["exists"] = false };
        var root = new JsonObject
        {
            ["version"] = version,
        };
        if (version == 2)
        {
            root["owner"] = new JsonObject
            {
                ["pid"] = ownerPid,
                ["token"] = ownerToken,
            };
        }

        root["config"] = configSnapshot;
        root["credentials"] = credentialsSnapshot;
        await File.WriteAllTextAsync(
            AccountMigrationStartFixture.JournalPath(home),
            root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
            CancellationToken.None);
    }

    private sealed class ExitedLiveness : IProcessLiveness
    {
        public ProcessLivenessResult Probe(int pid) => ProcessLivenessResult.Exited;
    }

    private sealed class FailingConfigStore(bool failFirstConfigWrite) : IOwnerOnlyFileStore
    {
        private bool _failed;

        public void EnsureDirectory(string directoryPath) => Directory.CreateDirectory(directoryPath);

        public async Task<byte[]?> ReadAllBytesAsync(
            string filePath,
            Action<string>? onRepairWarning,
            CancellationToken cancellationToken) =>
            File.Exists(filePath)
                ? await File.ReadAllBytesAsync(filePath, cancellationToken)
                : null;

        public async Task WriteAtomicallyAsync(
            string filePath,
            Func<Stream, CancellationToken, Task> writeContent,
            CancellationToken cancellationToken)
        {
            if (failFirstConfigWrite
                && !_failed
                && string.Equals(filePath, Path.Combine(Path.GetDirectoryName(filePath)!, "config.json"), StringComparison.Ordinal))
            {
                _failed = true;
                throw new IOException("config write failed");
            }

            string? directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await using var stream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None);
            await writeContent(stream, cancellationToken);
        }

        public async Task<bool> TryWriteAtomicallyIfAbsentAsync(
            string filePath,
            Func<Stream, CancellationToken, Task> writeContent,
            CancellationToken cancellationToken)
        {
            if (File.Exists(filePath))
            {
                return false;
            }

            await using var stream = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await writeContent(stream, cancellationToken);
            return true;
        }

        public Task DeleteIfExistsAsync(string filePath, CancellationToken cancellationToken)
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }

            return Task.CompletedTask;
        }
    }
}
