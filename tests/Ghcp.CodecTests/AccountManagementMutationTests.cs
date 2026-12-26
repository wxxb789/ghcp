using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Platform;
using Ghcp.Platform.Unix;

namespace Ghcp.CodecTests;

public sealed class AccountManagementMutationTests
{
    private const string DefaultCredentials =
        """{"version":1,"activeAccount":"default","accounts":{"default":{"githubToken":"Z2h1X0ZBS0VfMDAwMQ=="}}}""";

    private const string TwoAccountCredentials =
        """{"version":1,"activeAccount":"work","accounts":{"work":{"githubToken":"Z2h1X0ZBS0VfMDAwMQ=="},"stored-default":{"githubToken":"Z2h1X0ZBS0VfMDAwMg=="}}}""";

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

    [Test, Timeout(10_000)]
    public async Task BootstrapPersistsBaseLocalhostAndDedicatedHostname(CancellationToken ct)
    {
        using var context = new MutationContext(DefaultCredentials, """{"keep":1}""");
        MigrationSetup setup = context.CreateMigrationSetup("default", "default");

        await setup.Registry.BootstrapRoutingAsync(
            LegacyAccountMigration.DefaultAccountHostname,
            setup.Table,
            ct);

        const string expected =
            "{\n"
            + "  \"keep\": 1,\n"
            + "  \"accountRouting\": {\n"
            + "    \"baseHostname\": \"localhost\",\n"
            + "    \"defaultAccount\": \"default\",\n"
            + "    \"hostnames\": {\n"
            + "      \"default-account.localhost\": \"default\"\n"
            + "    }\n"
            + "  }\n"
            + "}";
        await Assert.That(await File.ReadAllTextAsync(context.Paths.ConfigPath, ct)).IsEqualTo(expected);
        await Assert.That(File.Exists(context.Paths.JournalPath)).IsFalse();
        await Assert.That(setup.Table.RoutingEnabled).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task PersistFailureRollsBackConfigAndSnapshot(CancellationToken ct)
    {
        using var context = new MutationContext(DefaultCredentials, """{"keep":1}""");
        MigrationSetup setup = context.CreateMigrationSetup("default", "default");
        GhcpConfigFile initialSnapshot = setup.ConfigStore.Current;
        bool failed = false;
        context.Store.WriteFailure = path =>
        {
            if (!failed && path == context.Paths.ConfigPath)
            {
                failed = true;
                return new IOException("config write failed");
            }

            return null;
        };

        AccountManagementException? caught = await CaptureAsync(() =>
            setup.Registry.BootstrapRoutingAsync(
                LegacyAccountMigration.DefaultAccountHostname,
                setup.Table,
                ct));

        await Assert.That(caught?.Message).IsEqualTo("Could not enable named-account routing.");
        await Assert.That(caught?.Status).IsEqualTo(500);
        await Assert.That(await File.ReadAllTextAsync(context.Paths.ConfigPath, ct)).IsEqualTo("""{"keep":1}""");
        await Assert.That(File.Exists(context.Paths.JournalPath)).IsFalse();
        await Assert.That(ReferenceEquals(setup.ConfigStore.Current, initialSnapshot)).IsTrue();
        await Assert.That(setup.Table.RoutingEnabled).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RebaseAppliesLocalChangePreservingConcurrentUnrelatedAndStoredBaseDefault(CancellationToken ct)
    {
        using var context = new MutationContext(
            TwoAccountCredentials,
            """
            {"accountRouting":{"baseHostname":"stored-base.localhost","defaultAccount":"stored-default","hostnames":{"stored-default.localhost":"stored-default"}}}
            """);
        MigrationSetup setup = context.CreateMigrationSetup("work", "work");

        await setup.Registry.BootstrapRoutingAsync(
            LegacyAccountMigration.DefaultAccountHostname,
            setup.Table,
            ct);

        const string expected =
            "{\n"
            + "  \"accountRouting\": {\n"
            + "    \"baseHostname\": \"stored-base.localhost\",\n"
            + "    \"defaultAccount\": \"stored-default\",\n"
            + "    \"hostnames\": {\n"
            + "      \"stored-default.localhost\": \"stored-default\",\n"
            + "      \"default-account.localhost\": \"work\"\n"
            + "    }\n"
            + "  }\n"
            + "}";
        await Assert.That(await File.ReadAllTextAsync(context.Paths.ConfigPath, ct)).IsEqualTo(expected);
        AccountRoutingSummary summary = setup.Registry.GetRoutingSummary();
        await Assert.That(summary).IsEqualTo(new AccountRoutingSummary("localhost", "work", true));
    }

    [Test, Timeout(10_000)]
    public async Task RebaseConflictOnTouchedHostname(CancellationToken ct)
    {
        using var context = new MutationContext(
            TwoAccountCredentials,
            """
            {"accountRouting":{"baseHostname":"base.localhost","defaultAccount":"work","hostnames":{"work.localhost":"work","default-account.localhost":"third"}}}
            """);
        MigrationSetup setup = context.CreateMigrationSetup("work", "work");
        byte[] before = await File.ReadAllBytesAsync(context.Paths.ConfigPath, ct);

        AccountManagementException? caught = await CaptureAsync(() =>
            setup.Registry.BootstrapRoutingAsync(
                LegacyAccountMigration.DefaultAccountHostname,
                setup.Table,
                ct));

        await Assert.That(caught?.Message).IsEqualTo(AccountRegistry.RoutingConflictMessage);
        await Assert.That(caught?.Status).IsEqualTo(409);
        await Assert.That(caught?.InnerException?.Message)
            .IsEqualTo("accountRouting hostname \"default-account.localhost\" was changed by another process.");
        await Assert.That((await File.ReadAllBytesAsync(context.Paths.ConfigPath, ct)).AsSpan().SequenceEqual(before)).IsTrue();
        await Assert.That(File.Exists(context.Paths.JournalPath)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task RoutingWriteConflict409Message(CancellationToken ct)
    {
        using var context = new MutationContext(DefaultCredentials, """{"accountRouting":42}""");
        MigrationSetup setup = context.CreateMigrationSetup("default", "default");
        byte[] before = await File.ReadAllBytesAsync(context.Paths.ConfigPath, ct);

        AccountManagementException? caught = await CaptureAsync(() =>
            setup.Registry.BootstrapRoutingAsync(
                LegacyAccountMigration.DefaultAccountHostname,
                setup.Table,
                ct));

        await Assert.That(caught?.Message).IsEqualTo(AccountRegistry.RoutingConflictMessage);
        await Assert.That(caught?.Status).IsEqualTo(409);
        await Assert.That((await File.ReadAllBytesAsync(context.Paths.ConfigPath, ct)).AsSpan().SequenceEqual(before)).IsTrue();
        await Assert.That(File.Exists(context.Paths.JournalPath)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task UnexpectedErrorWrappedAs500Message(CancellationToken ct)
    {
        using var context = new MutationContext("{not-valid-credentials", """{"keep":1}""");
        MigrationSetup setup = context.CreateMigrationSetup("default", "default");

        AccountManagementException? caught = await CaptureAsync(() =>
            setup.Registry.BootstrapRoutingAsync(
                LegacyAccountMigration.DefaultAccountHostname,
                setup.Table,
                ct));

        await Assert.That(caught?.Message).IsEqualTo("Could not enable named-account routing.");
        await Assert.That(caught?.Status).IsEqualTo(500);
        await Assert.That(caught?.InnerException).IsTypeOf<GitHubTokenStoreException>();
        await Assert.That(await File.ReadAllTextAsync(context.Paths.ConfigPath, ct)).IsEqualTo("""{"keep":1}""");
        await Assert.That(File.Exists(context.Paths.JournalPath)).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AccountManagementExceptionPropagatesUnchanged(CancellationToken ct)
    {
        using var context = new MutationContext(DefaultCredentials, """{"keep":1}""", existingJournal: true);
        MigrationSetup setup = context.CreateMigrationSetup("default", "default");
        byte[] journalBefore = await File.ReadAllBytesAsync(context.Paths.JournalPath, ct);

        AccountManagementException? caught = await CaptureAsync(() =>
            setup.Registry.BootstrapRoutingAsync(
                LegacyAccountMigration.DefaultAccountHostname,
                setup.Table,
                ct));

        await Assert.That(caught?.Message)
            .IsEqualTo($"Cannot start account management update while an unfinished account management transaction exists at {context.Paths.JournalPath}.");
        await Assert.That(caught?.Status).IsEqualTo(409);
        await Assert.That((await File.ReadAllBytesAsync(context.Paths.JournalPath, ct)).AsSpan().SequenceEqual(journalBefore)).IsTrue();
        await Assert.That(await File.ReadAllTextAsync(context.Paths.ConfigPath, ct)).IsEqualTo("""{"keep":1}""");
    }

    [Test, Timeout(10_000)]
    public async Task FailedMutationRestoresInMemorySnapshot(CancellationToken ct)
    {
        using var context = new MutationContext(DefaultCredentials, """{"keep":1}""");
        MigrationSetup setup = context.CreateMigrationSetup("default", "default");
        GhcpConfigFile initialSnapshot = setup.ConfigStore.Current;
        bool failed = false;
        context.Store.DeleteFailure = path =>
        {
            if (!failed && path == context.Paths.JournalPath)
            {
                failed = true;
                return new IOException("journal delete failed");
            }

            return null;
        };

        AccountManagementException? caught = await CaptureAsync(() =>
            setup.Registry.BootstrapRoutingAsync(
                LegacyAccountMigration.DefaultAccountHostname,
                setup.Table,
                ct));

        await Assert.That(caught?.Message).IsEqualTo("Could not enable named-account routing.");
        await Assert.That(caught?.Status).IsEqualTo(500);
        await Assert.That(ReferenceEquals(setup.ConfigStore.Current, initialSnapshot)).IsTrue();
        await Assert.That(setup.ConfigStore.Current.AccountRouting).IsNull();
        await Assert.That(await File.ReadAllTextAsync(context.Paths.ConfigPath, ct)).IsEqualTo("""{"keep":1}""");

        using var rollbackContext = new MutationContext(DefaultCredentials, """{"keep":1}""");
        MigrationSetup rollbackSetup = rollbackContext.CreateMigrationSetup("default", "default");
        rollbackContext.Store.DeleteFailure = path =>
            path == rollbackContext.Paths.JournalPath ? new IOException("journal delete failed") : null;

        AccountManagementException? rollbackCaught = await CaptureAsync(() =>
            rollbackSetup.Registry.BootstrapRoutingAsync(
                LegacyAccountMigration.DefaultAccountHostname,
                rollbackSetup.Table,
                ct));

        await Assert.That(rollbackCaught?.Message).IsEqualTo(AccountRegistry.RollbackFailureMessage);
        await Assert.That(rollbackCaught?.Status).IsEqualTo(500);
        await Assert.That(rollbackCaught?.InnerException).IsTypeOf<IOException>();
    }

    [Test, Timeout(10_000)]
    public async Task MigrationInstallsRoutedTableThroughConfigureAfterCommit(CancellationToken ct)
    {
        using var context = new MutationContext(DefaultCredentials, """{"keep":1}""");
        MigrationSetup setup = context.CreateMigrationSetup("default", "default");
        bool configuredBeforeCommit = false;
        bool sawJournalDelete = false;
        context.Store.OnDeleted = path =>
        {
            if (path == context.Paths.JournalPath && !sawJournalDelete)
            {
                sawJournalDelete = true;
                configuredBeforeCommit = setup.Table.RoutingEnabled;
            }
        };

        await setup.Registry.BootstrapRoutingAsync(
            LegacyAccountMigration.DefaultAccountHostname,
            setup.Table,
            ct);

        await Assert.That(sawJournalDelete).IsTrue();
        await Assert.That(configuredBeforeCommit).IsFalse();
        await Assert.That(setup.Table.RoutingEnabled).IsTrue();
        await Assert.That(setup.Table.Routing!.Hostnames["default-account.localhost"]).IsEqualTo("default");
    }

    private static async Task<AccountManagementException?> CaptureAsync(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (AccountManagementException ex)
        {
            return ex;
        }
    }

    private sealed class MigrationSetup(AccountRegistry registry, AccountRuntimeTable table, ConfigFileStore configStore)
    {
        public AccountRegistry Registry { get; } = registry;

        public AccountRuntimeTable Table { get; } = table;

        public ConfigFileStore ConfigStore { get; } = configStore;
    }

    private sealed class MutationContext : IDisposable
    {
        private readonly string _directory;

        public MutationContext(string credentialsJson, string configJson, bool existingJournal = false)
        {
            _directory = Directory.CreateTempSubdirectory("ghcp-mutation-").FullName;
            Paths = AccountManagementPaths.FromAppDirectory(_directory);
            Store = new AccountRegistryTestStore();
            File.WriteAllText(Paths.ConfigPath, configJson);
            File.WriteAllText(Paths.CredentialsPath, credentialsJson);
            if (existingJournal)
            {
                File.WriteAllText(
                    Paths.JournalPath,
                    "{\"version\":1,\"config\":{\"exists\":false},\"credentials\":{\"exists\":false}}");
            }
        }

        public AccountManagementPaths Paths { get; }

        public AccountRegistryTestStore Store { get; }

        public MigrationSetup CreateMigrationSetup(string activeAccount, string runtimeName)
        {
            LegacyAccountMigration migration = LegacyAccountMigration.Prepare(activeAccount, [activeAccount]);
            GhcpConfigFile snapshot;
            try
            {
                snapshot = new ConfigFileReader(Store)
                    .ReadAsync(Paths.ConfigPath, _ => { }, CancellationToken.None)
                    .GetAwaiter()
                    .GetResult();
            }
            catch (GhcpConfigurationException)
            {
                snapshot = GhcpConfigFile.Empty;
            }
            var configStore = new ConfigFileStore(Paths.ConfigPath, Store, _ => { }, initialSnapshot: snapshot);
            var tokenStore = new GitHubTokenStore(Store, new UnixCredentialProtector());
            var table = new AccountRuntimeTable();
            table.ConfigureLegacy(Runtime(runtimeName));
            var registry = new AccountRegistry(
                migration.Routing,
                routingEnabled: false,
                [Runtime(runtimeName)],
                Paths,
                Store,
                new MutationExitedLiveness(),
                configStore,
                tokenStore);
            return new MigrationSetup(registry, table, configStore);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
    }

    private sealed class MutationExitedLiveness : IProcessLiveness
    {
        public ProcessLivenessResult Probe(int pid) => ProcessLivenessResult.Exited;
    }
}
