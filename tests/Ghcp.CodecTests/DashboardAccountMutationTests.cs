using System.Text.Json;
using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubTokenStore;
using static Ghcp.CodecTests.DashboardAccountFixture;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardAccountMutationTests
{
    private const string TwoHostnames =
        """{"keep":1,"accountRouting":{"baseHostname":"localhost","defaultAccount":"a","hostnames":{"a.localhost":"a","b.localhost":"b"}}}""";

    private const string TwoAccounts = """{"version":1,"activeAccount":"a","accounts":{"a":{"githubToken":"Z2h1X0ZBS0VFX2E="},"b":{"githubToken":"Z2h1X0ZBS0VFX2I="}}}""";

    private static AccountRegistryAddRequest AddRequest(
        string accountName = "c",
        string hostname = "c.localhost",
        string? gheDomain = null,
        string token = "ghu_NEW_TOKEN") =>
        new(accountName, hostname, gheDomain, token);

    private static (DashboardAccountFixture Fixture, AccountRuntime Runtime) AddFixture(
        string accountName = "c",
        string hostname = "c.localhost")
    {
        CompiledAccountRouting routing = Routing("a", ("a", "a.localhost"), ("b", "b.localhost"));
        var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a"), Runtime("b")],
            TwoAccounts,
            TwoHostnames);
        _ = hostname;
        return (fixture, Runtime(accountName));
    }

    [Test]
    public async Task AddPersistsCredentialAndRoutingInJournal(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, AccountRuntime runtime) = AddFixture();
        using (fixture)
        {
            await fixture.Registry.AddAccountAsync(AddRequest(), runtime, cancellationToken: ct);
            await Assert.That(File.Exists(fixture.Paths.JournalPath)).IsFalse();
            GitHubCredentialSnapshot? snapshot = await fixture.TokenStore.ReadAsync(
                fixture.Paths.CredentialsPath,
                null,
                ct);
            await Assert.That(snapshot!.Accounts.ContainsKey("c")).IsTrue();
            await Assert.That(snapshot.Accounts["c"].GitHubToken).IsEqualTo("ghu_NEW_TOKEN");
            using JsonDocument document = JsonDocument.Parse(
                await File.ReadAllTextAsync(fixture.Paths.ConfigPath, ct));
            JsonElement hostnames = document.RootElement.GetProperty("accountRouting").GetProperty("hostnames");
            await Assert.That(hostnames.GetProperty("c.localhost").GetString()).IsEqualTo("c");
            await Assert.That(document.RootElement.GetProperty("keep").GetInt32()).IsEqualTo(1);
            await Assert.That(fixture.Publishes.Count).IsEqualTo(1);
            await Assert.That(fixture.Publishes[0].JournalPresent).IsTrue();
            await Assert.That(fixture.Registry.GetRoutingSummary().BaseHostname).IsEqualTo("localhost");
        }
    }

    [Test]
    public async Task AddPublishesRuntimeTableInJournal(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, AccountRuntime runtime) = AddFixture();
        using (fixture)
        {
            fixture.Store.OnDeleted = path =>
            {
                if (path == fixture.Paths.JournalPath)
                {
                    fixture.Events.Add("journal-deleted");
                }
            };
            await fixture.Registry.AddAccountAsync(AddRequest(), runtime, cancellationToken: ct);
            await Assert.That(fixture.Events.SequenceEqual(["publish", "journal-deleted"])).IsTrue();
            await Assert.That(ReferenceEquals(fixture.Table.Runtimes["c"], runtime)).IsTrue();
            await Assert.That(fixture.Table.Routing!.Hostnames["c.localhost"]).IsEqualTo("c");
        }
    }

    [Test]
    public async Task AddCredentialWriteFailureRollsBack(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, AccountRuntime runtime) = AddFixture();
        using (fixture)
        {
            byte[] credentialsBefore = await File.ReadAllBytesAsync(fixture.Paths.CredentialsPath, ct);
            byte[] configBefore = await File.ReadAllBytesAsync(fixture.Paths.ConfigPath, ct);
            bool failed = false;
            fixture.Store.WriteFailure = path =>
            {
                if (!failed && path == fixture.Paths.CredentialsPath)
                {
                    failed = true;
                    return new IOException("credential write failed");
                }

                return null;
            };
            AccountManagementException? caught = await CaptureAsync(() =>
                fixture.Registry.AddAccountAsync(AddRequest(), runtime, cancellationToken: ct));
            await Assert.That(caught?.Status).IsEqualTo(500);
            await Assert.That(caught?.Message).IsEqualTo(AccountRegistry.AddFailureMessage);
            await Assert.That((await File.ReadAllBytesAsync(fixture.Paths.CredentialsPath, ct)).SequenceEqual(credentialsBefore)).IsTrue();
            await Assert.That((await File.ReadAllBytesAsync(fixture.Paths.ConfigPath, ct)).SequenceEqual(configBefore)).IsTrue();
            await Assert.That(File.Exists(fixture.Paths.JournalPath)).IsFalse();
            await Assert.That(fixture.Publishes).IsEmpty();
            await Assert.That(fixture.Registry.GetSnapshot().Accounts.Count).IsEqualTo(2);
        }
    }

    [Test]
    public async Task AddRoutingWriteFailureRestoresCredential(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, AccountRuntime runtime) = AddFixture();
        using (fixture)
        {
            byte[] credentialsBefore = await File.ReadAllBytesAsync(fixture.Paths.CredentialsPath, ct);
            byte[] configBefore = await File.ReadAllBytesAsync(fixture.Paths.ConfigPath, ct);
            bool failed = false;
            fixture.Store.WriteFailure = path =>
            {
                if (!failed && path == fixture.Paths.ConfigPath)
                {
                    failed = true;
                    return new IOException("routing write failed");
                }

                return null;
            };
            AccountManagementException? caught = await CaptureAsync(() =>
                fixture.Registry.AddAccountAsync(AddRequest(), runtime, cancellationToken: ct));
            await Assert.That(caught?.Status).IsEqualTo(500);
            await Assert.That(caught?.Message).IsEqualTo(AccountRegistry.AddFailureMessage);
            await Assert.That((await File.ReadAllBytesAsync(fixture.Paths.CredentialsPath, ct)).SequenceEqual(credentialsBefore)).IsTrue();
            await Assert.That((await File.ReadAllBytesAsync(fixture.Paths.ConfigPath, ct)).SequenceEqual(configBefore)).IsTrue();
            await Assert.That(File.Exists(fixture.Paths.JournalPath)).IsFalse();
            await Assert.That(fixture.Publishes).IsEmpty();
        }
    }

    [Test]
    public async Task AddCommitFailureRollsBack(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, AccountRuntime runtime) = AddFixture();
        using (fixture)
        {
            byte[] credentialsBefore = await File.ReadAllBytesAsync(fixture.Paths.CredentialsPath, ct);
            byte[] configBefore = await File.ReadAllBytesAsync(fixture.Paths.ConfigPath, ct);
            bool failed = false;
            fixture.Store.DeleteFailure = path =>
            {
                if (!failed && path == fixture.Paths.JournalPath)
                {
                    failed = true;
                    return new IOException("commit failed");
                }

                return null;
            };
            AccountManagementException? caught = await CaptureAsync(() =>
                fixture.Registry.AddAccountAsync(AddRequest(), runtime, cancellationToken: ct));
            await Assert.That(caught?.Status).IsEqualTo(500);
            await Assert.That(caught?.Message).IsEqualTo(AccountRegistry.AddFailureMessage);
            await Assert.That((await File.ReadAllBytesAsync(fixture.Paths.CredentialsPath, ct)).SequenceEqual(credentialsBefore)).IsTrue();
            await Assert.That((await File.ReadAllBytesAsync(fixture.Paths.ConfigPath, ct)).SequenceEqual(configBefore)).IsTrue();
            await Assert.That(File.Exists(fixture.Paths.JournalPath)).IsFalse();
            await Assert.That(fixture.Registry.GetSnapshot().Routing.DefaultAccount).IsEqualTo("a");
        }
    }

    [Test]
    public async Task AddRollbackFailureReportsRecoveryMessage(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, AccountRuntime runtime) = AddFixture();
        using (fixture)
        {
            bool routingFailed = false;
            fixture.Store.WriteFailure = path =>
            {
                if (!routingFailed && path == fixture.Paths.ConfigPath)
                {
                    routingFailed = true;
                    return new IOException("routing write failed");
                }

                return null;
            };
            fixture.Store.DeleteFailure = path => path == fixture.Paths.JournalPath
                ? new IOException("journal delete failed")
                : null;
            AccountManagementException? caught = await CaptureAsync(() =>
                fixture.Registry.AddAccountAsync(AddRequest(), runtime, cancellationToken: ct));
            await Assert.That(caught?.Status).IsEqualTo(500);
            await Assert.That(caught?.Message).IsEqualTo(AccountRegistry.RollbackFailureMessage);
            await Assert.That(caught?.InnerException).IsTypeOf<IOException>();
        }
    }

    [Test]
    public async Task AddExistingAccountIs409(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, AccountRuntime runtime) = AddFixture("a", "new.localhost");
        using (fixture)
        {
            AccountManagementException? caught = await CaptureAsync(() =>
                fixture.Registry.AddAccountAsync(AddRequest("a", "new.localhost"), runtime, cancellationToken: ct));
            (int status, string message) = DashboardAccountCases.Error("addExistingAccount", account: "a");
            await Assert.That(caught?.Status).IsEqualTo(status);
            await Assert.That(caught?.Message).IsEqualTo(message);
        }
    }

    [Test]
    public async Task AddExistingHostnameIs409(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, AccountRuntime runtime) = AddFixture("c", "b.localhost");
        using (fixture)
        {
            AccountManagementException? caught = await CaptureAsync(() =>
                fixture.Registry.AddAccountAsync(AddRequest("c", "b.localhost"), runtime, cancellationToken: ct));
            (int status, string message) = DashboardAccountCases.Error("addExistingHostname", hostname: "b.localhost");
            await Assert.That(caught?.Status).IsEqualTo(status);
            await Assert.That(caught?.Message).IsEqualTo(message);
        }
    }

    [Test]
    public async Task AddBaseHostnameIs400(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, AccountRuntime runtime) = AddFixture("c", "localhost");
        using (fixture)
        {
            AccountManagementException? caught = await CaptureAsync(() =>
                fixture.Registry.AddAccountAsync(AddRequest("c", "localhost"), runtime, cancellationToken: ct));
            (int status, string message) = DashboardAccountCases.Error("addBaseHostname");
            await Assert.That(caught?.Status).IsEqualTo(status);
            await Assert.That(caught?.Message).IsEqualTo(message);
        }
    }

    [Test]
    public async Task AddReservedM365NameIs409(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, AccountRuntime runtime) = AddFixture("m365", "m365.localhost");
        using (fixture)
        {
            AccountManagementException? caught = await CaptureAsync(() =>
                fixture.Registry.AddAccountAsync(AddRequest("m365", "m365.localhost"), runtime, cancellationToken: ct));
            (int status, string message) = DashboardAccountCases.Error("addReservedM365");
            await Assert.That(caught?.Status).IsEqualTo(status);
            await Assert.That(caught?.Message).IsEqualTo(message);
        }
    }

    [Test]
    public async Task AddInvalidNameIs400(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, AccountRuntime runtime) = AddFixture("bad name", "new.localhost");
        using (fixture)
        {
            AccountManagementException? caught = await CaptureAsync(() =>
                fixture.Registry.AddAccountAsync(AddRequest("bad name", "new.localhost"), runtime, cancellationToken: ct));
            (int status, string message) = DashboardAccountCases.Error("invalidAccountName");
            await Assert.That(caught?.Status).IsEqualTo(status);
            await Assert.That(caught?.Message).IsEqualTo(message);
        }
    }

    [Test]
    public async Task AddInvalidHostnameIs400(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, AccountRuntime runtime) = AddFixture("c", "127.0.0.1");
        using (fixture)
        {
            AccountManagementException? caught = await CaptureAsync(() =>
                fixture.Registry.AddAccountAsync(AddRequest("c", "127.0.0.1"), runtime, cancellationToken: ct));
            (int status, string message) = DashboardAccountCases.Error("invalidHostname");
            await Assert.That(caught?.Status).IsEqualTo(status);
            await Assert.That(caught?.Message).IsEqualTo(message);
        }
    }

    [Test]
    public async Task AddInvalidGheDomainIs400(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, AccountRuntime runtime) = AddFixture();
        using (fixture)
        {
            AccountManagementException? caught = await CaptureAsync(() =>
                fixture.Registry.AddAccountAsync(
                    AddRequest(gheDomain: "company.example.com"),
                    runtime,
                    cancellationToken: ct));
            (int status, string message) = DashboardAccountCases.Error("invalidGheDomain");
            await Assert.That(caught?.Status).IsEqualTo(status);
            await Assert.That(caught?.Message).IsEqualTo(message);
        }
    }

    [Test]
    public async Task AddRoutingDisabledIs409(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "default-account.localhost"));
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: false,
            [Runtime("a")],
            Credentials(("a", "ghu_a", null)),
            """{"keep":1}""");
        AccountManagementException? caught = await CaptureAsync(() =>
            fixture.Registry.AddAccountAsync(AddRequest("c", "c.localhost"), Runtime("c"), cancellationToken: ct));
        await Assert.That(caught?.Status).IsEqualTo(409);
        await Assert.That(caught?.Message).IsEqualTo("Enable named-account routing before adding another account.");
    }

    [Test]
    public async Task RemovePersistsCredentialAndRoutingInJournal(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "a.localhost"), ("b", "b.localhost"));
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a"), Runtime("b")],
            Credentials("a", ("a", "ghu_a", null), ("b", "ghu_b", null)),
            TwoHostnames);
        AccountRoutingSummary summary = await fixture.Registry.RemoveAccountAsync(
            new AccountRegistryRemoveRequest("b"),
            ct);
        await Assert.That(summary.DefaultAccount).IsEqualTo("a");
        await Assert.That(File.Exists(fixture.Paths.JournalPath)).IsFalse();
        GitHubCredentialSnapshot? snapshot = await fixture.TokenStore.ReadAsync(fixture.Paths.CredentialsPath, null, ct);
        await Assert.That(snapshot!.Accounts.ContainsKey("b")).IsFalse();
        await Assert.That(snapshot.Accounts.ContainsKey("a")).IsTrue();
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(fixture.Paths.ConfigPath, ct));
        JsonElement hostnames = document.RootElement.GetProperty("accountRouting").GetProperty("hostnames");
        await Assert.That(hostnames.TryGetProperty("b.localhost", out _)).IsFalse();
        await Assert.That(hostnames.GetProperty("a.localhost").GetString()).IsEqualTo("a");
        await Assert.That(fixture.Publishes.Count).IsEqualTo(1);
        await Assert.That(fixture.Publishes[0].JournalPresent).IsTrue();
    }

    [Test]
    public async Task RemoveCredentialWriteFailureRollsBack(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "a.localhost"), ("b", "b.localhost"));
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a"), Runtime("b")],
            Credentials("a", ("a", "ghu_a", null), ("b", "ghu_b", null)),
            TwoHostnames);
        byte[] credentialsBefore = await File.ReadAllBytesAsync(fixture.Paths.CredentialsPath, ct);
        bool failed = false;
        fixture.Store.WriteFailure = path =>
        {
            if (!failed && path == fixture.Paths.CredentialsPath)
            {
                failed = true;
                return new IOException("credential write failed");
            }

            return null;
        };
        AccountManagementException? caught = await CaptureAsync(() =>
            fixture.Registry.RemoveAccountAsync(new AccountRegistryRemoveRequest("b"), ct));
        await Assert.That(caught?.Status).IsEqualTo(500);
        await Assert.That(caught?.Message).IsEqualTo(AccountRegistry.RemoveFailureMessage);
        await Assert.That((await File.ReadAllBytesAsync(fixture.Paths.CredentialsPath, ct)).SequenceEqual(credentialsBefore)).IsTrue();
        await Assert.That(File.Exists(fixture.Paths.JournalPath)).IsFalse();
        await Assert.That(fixture.Publishes).IsEmpty();
    }

    [Test]
    public async Task RemoveRoutingWriteFailureRestoresCredential(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "a.localhost"), ("b", "b.localhost"));
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a"), Runtime("b")],
            Credentials("a", ("a", "ghu_a", null), ("b", "ghu_b", null)),
            TwoHostnames);
        byte[] credentialsBefore = await File.ReadAllBytesAsync(fixture.Paths.CredentialsPath, ct);
        byte[] configBefore = await File.ReadAllBytesAsync(fixture.Paths.ConfigPath, ct);
        bool routingFailed = false;
        fixture.Store.WriteFailure = path =>
        {
            if (!routingFailed && path == fixture.Paths.ConfigPath)
            {
                routingFailed = true;
                return new IOException("routing write failed");
            }

            return null;
        };
        AccountManagementException? caught = await CaptureAsync(() =>
            fixture.Registry.RemoveAccountAsync(new AccountRegistryRemoveRequest("b"), ct));
        await Assert.That(caught?.Status).IsEqualTo(500);
        await Assert.That(caught?.Message).IsEqualTo(AccountRegistry.RemoveFailureMessage);
        await Assert.That((await File.ReadAllBytesAsync(fixture.Paths.CredentialsPath, ct)).SequenceEqual(credentialsBefore)).IsTrue();
        await Assert.That((await File.ReadAllBytesAsync(fixture.Paths.ConfigPath, ct)).SequenceEqual(configBefore)).IsTrue();
        await Assert.That(File.Exists(fixture.Paths.JournalPath)).IsFalse();
        await Assert.That(fixture.Publishes).IsEmpty();
    }

    [Test]
    public async Task RemoveLastCredentialDeletesCredentialsFile(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "a.localhost"), ("b", "b.localhost"));
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a"), Runtime("b")],
            Credentials("b", ("b", "ghu_b", null)),
            TwoHostnames);
        AccountRoutingSummary summary = await fixture.Registry.RemoveAccountAsync(
            new AccountRegistryRemoveRequest("b"),
            ct);
        await Assert.That(File.Exists(fixture.Paths.CredentialsPath)).IsFalse();
        await Assert.That(summary.DefaultAccount).IsEqualTo("a");
        AccountSnapshotEntry only = fixture.Registry.GetSnapshot().Accounts.Single();
        await Assert.That(only.Name).IsEqualTo("a");
    }

    [Test]
    public async Task RemoveActiveAccountReplacementSelectsFirstSorted(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing(
            "c",
            ("a", "a.localhost"),
            ("B", "b.localhost"),
            ("active", "active.localhost"),
            ("c", "c.localhost"));
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a"), Runtime("B"), Runtime("active"), Runtime("c")],
            Credentials("active", ("a", "ghu_a", null), ("B", "ghu_b", null), ("active", "ghu_x", null), ("c", "ghu_c", null)),
            """
            {"accountRouting":{"baseHostname":"localhost","defaultAccount":"c","hostnames":{"a.localhost":"a","b.localhost":"B","active.localhost":"active","c.localhost":"c"}}}
            """);
        await fixture.Registry.RemoveAccountAsync(new AccountRegistryRemoveRequest("active"), ct);
        GitHubCredentialSnapshot? snapshot = await fixture.TokenStore.ReadAsync(fixture.Paths.CredentialsPath, null, ct);
        await Assert.That(snapshot!.ActiveAccount).IsEqualTo("B");
    }

    [Test]
    public async Task RemoveDefaultAccountIs409(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "a.localhost"), ("b", "b.localhost"));
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a"), Runtime("b")],
            Credentials("a", ("a", "ghu_a", null), ("b", "ghu_b", null)),
            TwoHostnames);
        AccountManagementException? caught = await CaptureAsync(() =>
            fixture.Registry.RemoveAccountAsync(new AccountRegistryRemoveRequest("a"), ct));
        (int status, string message) = DashboardAccountCases.Error("removeDefaultOrOnly");
        await Assert.That(caught?.Status).IsEqualTo(status);
        await Assert.That(caught?.Message).IsEqualTo(message);
        await Assert.That(fixture.Publishes).IsEmpty();
    }

    [Test]
    public async Task RemoveOnlyAccountIs409(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "a.localhost"));
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a")],
            Credentials("a", ("a", "ghu_a", null)),
            """{"accountRouting":{"baseHostname":"localhost","defaultAccount":"a","hostnames":{"a.localhost":"a"}}}""");
        AccountManagementException? caught = await CaptureAsync(() =>
            fixture.Registry.RemoveAccountAsync(new AccountRegistryRemoveRequest("a"), ct));
        await Assert.That(caught?.Status).IsEqualTo(409);
        await Assert.That(caught?.Message).IsEqualTo("Choose another default target before removing this account.");
    }

    [Test]
    public async Task RemoveMissingAccountIs404(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "a.localhost"), ("b", "b.localhost"));
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a"), Runtime("b")],
            Credentials("a", ("a", "ghu_a", null), ("b", "ghu_b", null)),
            TwoHostnames);
        AccountManagementException? caught = await CaptureAsync(() =>
            fixture.Registry.RemoveAccountAsync(new AccountRegistryRemoveRequest("missing"), ct));
        (int status, string message) = DashboardAccountCases.Error("removeMissing", account: "missing");
        await Assert.That(caught?.Status).IsEqualTo(status);
        await Assert.That(caught?.Message).IsEqualTo(message);
    }

    [Test]
    public async Task RemoveStopsRefreshCleanupAfterCommit(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "a.localhost"), ("b", "b.localhost"));
        int cleanups = 0;
        var order = new List<string>();
        var cleanupsMap = new Dictionary<string, Action>(StringComparer.Ordinal)
        {
            ["b"] = () =>
            {
                cleanups++;
                order.Add("cleanup");
            },
        };
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a"), Runtime("b")],
            Credentials("a", ("a", "ghu_a", null), ("b", "ghu_b", null)),
            TwoHostnames,
            cleanupsMap);
        fixture.Store.OnDeleted = path =>
        {
            if (path == fixture.Paths.JournalPath)
            {
                order.Add("journal");
            }
        };
        bool routingFailed = false;
        fixture.Store.WriteFailure = path =>
        {
            if (!routingFailed && path == fixture.Paths.ConfigPath)
            {
                routingFailed = true;
                return new IOException("routing write failed");
            }

            return null;
        };
        AccountManagementException? failed = await CaptureAsync(() =>
            fixture.Registry.RemoveAccountAsync(new AccountRegistryRemoveRequest("b"), ct));
        await Assert.That(failed?.Status).IsEqualTo(500);
        await Assert.That(cleanups).IsEqualTo(0);
        await Assert.That(fixture.Registry.GetSnapshot().Accounts.Count).IsEqualTo(2);
        fixture.Store.WriteFailure = null;
        await fixture.Registry.RemoveAccountAsync(new AccountRegistryRemoveRequest("b"), ct);
        await Assert.That(cleanups).IsEqualTo(1);
        await Assert.That(order.IndexOf("journal")).IsLessThan(order.IndexOf("cleanup"));
        await fixture.Registry.StopAsync();
        await Assert.That(cleanups).IsEqualTo(1);
    }

    [Test]
    public async Task DefaultPersistsAndPublishes(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "a.localhost"), ("b", "b.localhost"));
        AccountRuntime runtimeA = Runtime("a");
        AccountRuntime runtimeB = Runtime("b");
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [runtimeA, runtimeB],
            TwoAccounts,
            TwoHostnames);
        AccountRoutingSummary summary = await fixture.Registry.SetDefaultAccountAsync(
            new AccountRegistryDefaultRequest("b"),
            ct);
        await Assert.That(summary).IsEqualTo(new AccountRoutingSummary("localhost", "b", true));
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(fixture.Paths.ConfigPath, ct));
        await Assert.That(document.RootElement.GetProperty("accountRouting").GetProperty("defaultAccount").GetString()).IsEqualTo("b");
        await Assert.That(fixture.Publishes.Count).IsEqualTo(1);
        await Assert.That(fixture.Publishes[0].JournalPresent).IsTrue();
        await Assert.That(ReferenceEquals(fixture.Table.DefaultRuntime, runtimeB)).IsTrue();
        await Assert.That(ReferenceEquals(fixture.Table.Runtimes["a"], runtimeA)).IsTrue();
        await Assert.That(fixture.Table.Routing!.Hostnames["a.localhost"]).IsEqualTo("a");
        await Assert.That(fixture.Table.Routing.Hostnames["b.localhost"]).IsEqualTo("b");
    }

    [Test]
    public async Task DefaultSameDefaultIsNoOp(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "a.localhost"), ("b", "b.localhost"));
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a"), Runtime("b")],
            TwoAccounts,
            TwoHostnames);
        byte[] configBefore = await File.ReadAllBytesAsync(fixture.Paths.ConfigPath, ct);
        AccountRoutingSummary summary = await fixture.Registry.SetDefaultAccountAsync(
            new AccountRegistryDefaultRequest("a"),
            ct);
        await Assert.That(summary).IsEqualTo(new AccountRoutingSummary("localhost", "a", true));
        await Assert.That(fixture.Publishes).IsEmpty();
        await Assert.That((await File.ReadAllBytesAsync(fixture.Paths.ConfigPath, ct)).SequenceEqual(configBefore)).IsTrue();
    }

    [Test]
    public async Task DefaultMissingAccountIs404(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "a.localhost"), ("b", "b.localhost"));
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a"), Runtime("b")],
            TwoAccounts,
            TwoHostnames);
        AccountManagementException? caught = await CaptureAsync(() =>
            fixture.Registry.SetDefaultAccountAsync(new AccountRegistryDefaultRequest("missing"), ct));
        (int status, string message) = DashboardAccountCases.Error("defaultMissing", account: "missing");
        await Assert.That(caught?.Status).IsEqualTo(status);
        await Assert.That(caught?.Message).IsEqualTo(message);
    }

    [Test]
    public async Task DefaultRoutingDisabledIs409(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "default-account.localhost"));
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: false,
            [Runtime("a")],
            Credentials(("a", "ghu_a", null)),
            """{"keep":1}""");
        AccountManagementException? caught = await CaptureAsync(() =>
            fixture.Registry.SetDefaultAccountAsync(new AccountRegistryDefaultRequest("a"), ct));
        await Assert.That(caught?.Status).IsEqualTo(409);
        await Assert.That(caught?.Message).IsEqualTo("Enable named-account routing before changing the default account.");
    }

    [Test]
    public async Task RebaseDropsRemovedTargetHostnames(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "a.localhost"), ("b", "b.localhost"));
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a"), Runtime("b")],
            Credentials("a", ("a", "ghu_a", null), ("b", "ghu_b", null)),
            """
            {"accountRouting":{"baseHostname":"stored-base.localhost","defaultAccount":"a","hostnames":{"a.localhost":"a","b.localhost":"b","alias.localhost":"b"}}}
            """);
        await fixture.Registry.RemoveAccountAsync(new AccountRegistryRemoveRequest("b"), ct);
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(fixture.Paths.ConfigPath, ct));
        JsonElement accountRouting = document.RootElement.GetProperty("accountRouting");
        await Assert.That(accountRouting.GetProperty("baseHostname").GetString()).IsEqualTo("stored-base.localhost");
        await Assert.That(accountRouting.GetProperty("defaultAccount").GetString()).IsEqualTo("a");
        JsonElement hostnames = accountRouting.GetProperty("hostnames");
        await Assert.That(hostnames.TryGetProperty("alias.localhost", out _)).IsFalse();
        await Assert.That(hostnames.TryGetProperty("b.localhost", out _)).IsFalse();
        await Assert.That(hostnames.GetProperty("a.localhost").GetString()).IsEqualTo("a");
    }

    [Test]
    public async Task FailedPublishRepublishesPrevious(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, AccountRuntime runtime) = AddFixture();
        using (fixture)
        {
            bool failed = false;
            fixture.Store.DeleteFailure = path =>
            {
                if (!failed && path == fixture.Paths.JournalPath)
                {
                    failed = true;
                    return new IOException("commit failed after publish");
                }

                return null;
            };
            AccountManagementException? caught = await CaptureAsync(() =>
                fixture.Registry.AddAccountAsync(AddRequest(), runtime, cancellationToken: ct));
            await Assert.That(caught?.Status).IsEqualTo(500);
            await Assert.That(fixture.Publishes.Count).IsEqualTo(2);
            await Assert.That(fixture.Publishes[0].Routing.Hostnames.ContainsKey("c.localhost")).IsTrue();
            await Assert.That(fixture.Publishes[1].Routing.Hostnames.ContainsKey("c.localhost")).IsFalse();
            await Assert.That(fixture.Table.Routing!.Hostnames.ContainsKey("c.localhost")).IsFalse();
            await Assert.That(fixture.Registry.GetSnapshot().Routing.DefaultAccount).IsEqualTo("a");
            await Assert.That(fixture.Table.Runtimes.ContainsKey("c")).IsFalse();
        }
    }

    [Test]
    public async Task BootstrapAlreadyEnabledIs409(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "a.localhost"));
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a")],
            Credentials("a", ("a", "ghu_a", null)),
            """{"accountRouting":{"baseHostname":"localhost","defaultAccount":"a","hostnames":{"a.localhost":"a"}}}""");
        AccountManagementException? invalid = await CaptureAsync(() =>
            fixture.Registry.BootstrapAccountRoutingAsync(new AccountBootstrapRequest("127.0.0.1"), fixture.Table, ct));
        await Assert.That(invalid?.Status).IsEqualTo(400);
        await Assert.That(invalid?.Message).IsEqualTo("Invalid account hostname.");
        AccountManagementException? caught = await CaptureAsync(() =>
            fixture.Registry.BootstrapAccountRoutingAsync(new AccountBootstrapRequest("new.localhost"), fixture.Table, ct));
        await Assert.That(caught?.Status).IsEqualTo(409);
        await Assert.That(caught?.Message).IsEqualTo("Named-account routing is already enabled.");
        await Assert.That(fixture.Publishes).IsEmpty();
    }

    [Test]
    public async Task BootstrapHostnameEqualsBaseIs400(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "default-account.localhost"));
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: false,
            [Runtime("a")],
            Credentials("a", ("a", "ghu_a", null)),
            """{"keep":1}""");
        AccountManagementException? caught = await CaptureAsync(() =>
            fixture.Registry.BootstrapAccountRoutingAsync(new AccountBootstrapRequest("localhost"), fixture.Table, ct));
        await Assert.That(caught?.Status).IsEqualTo(400);
        await Assert.That(caught?.Message).IsEqualTo("A dedicated account hostname must differ from the base hostname.");
        await Assert.That(File.Exists(fixture.Paths.JournalPath)).IsFalse();
        await Assert.That(fixture.Table.RoutingEnabled).IsFalse();
    }

    [Test]
    public async Task BootstrapGuardsDelegateTo0013bAfterCommitConfigure(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "default-account.localhost"));
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: false,
            [Runtime("a")],
            Credentials("a", ("a", "ghu_a", null)),
            """{"keep":1}""");
        bool configuredBeforeJournalDelete = true;
        bool sawDelete = false;
        fixture.Store.OnDeleted = path =>
        {
            if (path == fixture.Paths.JournalPath && !sawDelete)
            {
                sawDelete = true;
                configuredBeforeJournalDelete = fixture.Table.RoutingEnabled;
            }
        };
        AccountRoutingSummary summary = await fixture.Registry.BootstrapAccountRoutingAsync(
            new AccountBootstrapRequest("work-account.localhost"),
            fixture.Table,
            ct);
        await Assert.That(sawDelete).IsTrue();
        await Assert.That(configuredBeforeJournalDelete).IsFalse();
        await Assert.That(summary.RoutingEnabled).IsTrue();
        await Assert.That(fixture.Registry.GetRoutingSummary().RoutingEnabled).IsTrue();
        await Assert.That(fixture.Table.RoutingEnabled).IsTrue();
        await Assert.That(fixture.Table.Routing!.Hostnames["work-account.localhost"]).IsEqualTo("a");
        await Assert.That(File.Exists(fixture.Paths.JournalPath)).IsFalse();
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(fixture.Paths.ConfigPath, ct));
        await Assert.That(document.RootElement.GetProperty("accountRouting").GetProperty("hostnames")
            .GetProperty("work-account.localhost").GetString()).IsEqualTo("a");
    }
}
