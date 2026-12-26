using System.Text;
using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Platform;
using Ghcp.Platform.Unix;

namespace Ghcp.CodecTests;

public sealed class LegacyAccountMigrationTests
{
    private static AccountRuntime Runtime(string name) => new()
    {
        Name = name,
        TargetKind = AccountTargetKind.Github,
        GitHubToken = "ghu_test",
        GitHubApiBaseUrl = new Uri("https://api.test/"),
        Bearer = null!,
        Catalog = null!,
        Queue = null!,
        Dispatcher = null!,
        Guard = null,
    };

    private static readonly string CredentialsJson =
        """{"version":1,"activeAccount":"default","accounts":{"default":{"githubToken":"Z2h1X0ZBS0VfMDAwMQ=="}}}""";

    [Test, Timeout(10_000)]
    public async Task PrepareDefaultAccountRouting(CancellationToken ct)
    {
        LegacyAccountMigration migration = LegacyAccountMigration.Prepare("default", ["default"]);

        await Assert.That(migration.AccountName).IsEqualTo("default");
        await Assert.That(migration.Routing.BaseHostname).IsEqualTo("localhost");
        await Assert.That(migration.Routing.DefaultAccount).IsEqualTo("default");
        await Assert.That(migration.Routing.Hostnames.Count).IsEqualTo(1);
        await Assert.That(migration.Routing.Hostnames["default-account.localhost"]).IsEqualTo("default");
        await Assert.That(migration.Routing.Kinds["default"]).IsEqualTo(AccountTargetKind.Github);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task PrepareNamedAccountRouting(CancellationToken ct)
    {
        LegacyAccountMigration migration = LegacyAccountMigration.Prepare(" work ", ["work"]);

        await Assert.That(migration.AccountName).IsEqualTo("work");
        await Assert.That(migration.Routing.DefaultAccount).IsEqualTo("work");
        await Assert.That(migration.Routing.Hostnames["default-account.localhost"]).IsEqualTo("work");
        await Assert.That(migration.Routing.BaseHostname).IsEqualTo("localhost");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task PrepareRejectsZeroAndMultipleAccounts(CancellationToken ct)
    {
        string? zero = Capture(() => LegacyAccountMigration.Prepare("a", []));
        string? multiple = Capture(() => LegacyAccountMigration.Prepare("a", ["a", "b"]));

        await Assert.That(zero).IsEqualTo("Legacy Dashboard migration requires exactly one stored GitHub account.");
        await Assert.That(multiple).IsEqualTo("Legacy Dashboard migration requires exactly one stored GitHub account.");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task PrepareRejectsIncompatibleAccountName(CancellationToken ct)
    {
        string? error = Capture(() => LegacyAccountMigration.Prepare("bad name", ["good"]));
        string? mismatchedActive = Capture(() => LegacyAccountMigration.Prepare("WORK", ["work"]));

        await Assert.That(error)
            .IsEqualTo("Expected an account name containing only letters, numbers, dot, underscore, or hyphen, received \"bad name\".");
        await Assert.That(mismatchedActive).IsEqualTo("accountRouting selects missing default account \"WORK\".");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BootstrapPersistsAccountRoutingInJournalAndConfiguresRoutedTable(CancellationToken ct)
    {
        string directory = Directory.CreateTempSubdirectory("ghcp-migration-").FullName;
        try
        {
            AccountManagementPaths paths = AccountManagementPaths.FromAppDirectory(directory);
            var fileStore = new AccountRegistryTestStore();
            await File.WriteAllTextAsync(paths.ConfigPath, """{"keep":true}""", ct);
            await File.WriteAllTextAsync(paths.CredentialsPath, CredentialsJson, ct);
            var tokenStore = new GitHubTokenStore(fileStore, new UnixCredentialProtector());
            var configStore = CreateConfigStore(paths, fileStore);
            LegacyAccountMigration migration = LegacyAccountMigration.Prepare("default", ["default"]);
            AccountRuntime runtime = Runtime("default");
            var table = new AccountRuntimeTable();
            table.ConfigureLegacy(runtime);
            bool journalPresentDuringWrite = false;
            fileStore.OnWriteStarted = path =>
            {
                if (path == paths.ConfigPath)
                {
                    journalPresentDuringWrite = File.Exists(paths.JournalPath);
                }
            };

            AccountRegistry registry = await LegacyAccountMigration.BootstrapAsync(
                migration,
                runtime,
                table,
                paths,
                fileStore,
                new LegacyMigrationExitedLiveness(),
                configStore,
                tokenStore,
                warn: null,
                ct);

            await Assert.That(journalPresentDuringWrite).IsTrue();
            await Assert.That(File.Exists(paths.JournalPath)).IsFalse();
            const string expected =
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
            await Assert.That(await File.ReadAllTextAsync(paths.ConfigPath, ct)).IsEqualTo(expected);
            await Assert.That(table.RoutingEnabled).IsTrue();
            await Assert.That(table.Routing!.BaseHostname).IsEqualTo("localhost");
            await Assert.That(table.Routing.DefaultAccount).IsEqualTo("default");
            await Assert.That(table.Routing.Hostnames["default-account.localhost"]).IsEqualTo("default");
            await Assert.That(table.DefaultRuntime.Name).IsEqualTo("default");
            AccountRoutingSummary summary = registry.GetRoutingSummary();
            await Assert.That(summary).IsEqualTo(new AccountRoutingSummary("localhost", "default", true));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test, Timeout(10_000)]
    public async Task BootstrapFailureRollsBackConfigAndLeavesLegacyTable(CancellationToken ct)
    {
        string directory = Directory.CreateTempSubdirectory("ghcp-migration-").FullName;
        try
        {
            AccountManagementPaths paths = AccountManagementPaths.FromAppDirectory(directory);
            var fileStore = new AccountRegistryTestStore();
            const string original = """{"keep":true}""";
            await File.WriteAllTextAsync(paths.ConfigPath, original, ct);
            await File.WriteAllTextAsync(paths.CredentialsPath, CredentialsJson, ct);
            var tokenStore = new GitHubTokenStore(fileStore, new UnixCredentialProtector());
            var configStore = CreateConfigStore(paths, fileStore);
            LegacyAccountMigration migration = LegacyAccountMigration.Prepare("default", ["default"]);
            AccountRuntime runtime = Runtime("default");
            var table = new AccountRuntimeTable();
            table.ConfigureLegacy(runtime);
            bool failed = false;
            fileStore.WriteFailure = path =>
            {
                if (!failed && path == paths.ConfigPath)
                {
                    failed = true;
                    return new IOException("config write failed");
                }

                return null;
            };

            AccountManagementException? caught = null;
            try
            {
                await LegacyAccountMigration.BootstrapAsync(
                    migration,
                    runtime,
                    table,
                    paths,
                    fileStore,
                    new LegacyMigrationExitedLiveness(),
                    configStore,
                    tokenStore,
                    warn: null,
                    ct);
            }
            catch (AccountManagementException ex)
            {
                caught = ex;
            }

            await Assert.That(caught?.Message).IsEqualTo("Could not enable named-account routing.");
            await Assert.That(caught?.Status).IsEqualTo(500);
            await Assert.That(await File.ReadAllTextAsync(paths.ConfigPath, ct)).IsEqualTo(original);
            await Assert.That(File.Exists(paths.JournalPath)).IsFalse();
            await Assert.That(table.RoutingEnabled).IsFalse();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static ConfigFileStore CreateConfigStore(AccountManagementPaths paths, IOwnerOnlyFileStore fileStore)
    {
        GhcpConfigFile snapshot = File.Exists(paths.ConfigPath)
            ? new ConfigFileReader(fileStore).ReadAsync(paths.ConfigPath, _ => { }, CancellationToken.None)
                .GetAwaiter()
                .GetResult()
            : GhcpConfigFile.Empty;
        return new ConfigFileStore(paths.ConfigPath, fileStore, _ => { }, initialSnapshot: snapshot);
    }

    private static string? Capture(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
    }

    private sealed class LegacyMigrationExitedLiveness : IProcessLiveness
    {
        public ProcessLivenessResult Probe(int pid) => ProcessLivenessResult.Exited;
    }
}
