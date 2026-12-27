using System.Text.Json;
using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Kernel.UpstreamCredentials;
using static Ghcp.CodecTests.DashboardAccountFixture;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardAccountReviewTests
{
    private const string TwoHostnames =
        """{"keep":1,"accountRouting":{"baseHostname":"localhost","defaultAccount":"a","hostnames":{"a.localhost":"a","b.localhost":"b"}}}""";

    private const string TwoAccounts = """{"version":1,"activeAccount":"a","accounts":{"a":{"githubToken":"Z2h1X0ZBS0VFX2E="},"b":{"githubToken":"Z2h1X0ZBS0VFX2I="}}}""";

    private static AccountRegistryAddRequest AddRequest() => new("c", "c.localhost", null, "ghu_NEW_TOKEN");

    private static (DashboardAccountFixture Fixture, AccountRuntime Runtime) AddFixture()
    {
        CompiledAccountRouting routing = Routing("a", ("a", "a.localhost"), ("b", "b.localhost"));
        var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a"), Runtime("b")],
            TwoAccounts,
            TwoHostnames);
        return (fixture, Runtime("c"));
    }

    [Test]
    public async Task StartupRuntimeBearersDisposeOnlyAfterRemoveCommitAndOnStop(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "a.localhost"), ("b", "b.localhost"));
        var bearerA = new DisposableBearer();
        var bearerB = new DisposableBearer();
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [RuntimeWithBearer("a", bearerA), RuntimeWithBearer("b", bearerB)],
            TwoAccounts,
            TwoHostnames);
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
        await Assert.That(bearerB.DisposeCount).IsEqualTo(0);
        await Assert.That(bearerA.DisposeCount).IsEqualTo(0);
        fixture.Store.WriteFailure = null;
        await fixture.Registry.RemoveAccountAsync(new AccountRegistryRemoveRequest("b"), ct);
        await Assert.That(bearerB.DisposeCount).IsEqualTo(1);
        await Assert.That(bearerA.DisposeCount).IsEqualTo(0);
        await fixture.Registry.StopAsync();
        await Assert.That(bearerA.DisposeCount).IsEqualTo(1);
        await Assert.That(bearerB.DisposeCount).IsEqualTo(1);
    }

    [Test]
    public async Task DefaultRebasesOverAccountAddedByAnotherProcess(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "a.localhost"), ("b", "b.localhost"));
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a"), Runtime("b")],
            TwoAccounts,
            TwoHostnames);
        await File.WriteAllTextAsync(
            fixture.Paths.CredentialsPath,
            Credentials("a", ("a", "ghu_a", null), ("b", "ghu_b", null), ("c", "ghu_c", null)),
            ct);
        await File.WriteAllTextAsync(
            fixture.Paths.ConfigPath,
            """{"accountRouting":{"baseHostname":"localhost","defaultAccount":"a","hostnames":{"a.localhost":"a","b.localhost":"b","c.localhost":"c"}}}""",
            ct);
        AccountRoutingSummary summary = await fixture.Registry.SetDefaultAccountAsync(
            new AccountRegistryDefaultRequest("b"),
            ct);
        await Assert.That(summary.DefaultAccount).IsEqualTo("b");
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(fixture.Paths.ConfigPath, ct));
        JsonElement accountRouting = document.RootElement.GetProperty("accountRouting");
        await Assert.That(accountRouting.GetProperty("defaultAccount").GetString()).IsEqualTo("b");
        JsonElement hostnames = accountRouting.GetProperty("hostnames");
        await Assert.That(hostnames.GetProperty("a.localhost").GetString()).IsEqualTo("a");
        await Assert.That(hostnames.GetProperty("b.localhost").GetString()).IsEqualTo("b");
        await Assert.That(hostnames.GetProperty("c.localhost").GetString()).IsEqualTo("c");
        await Assert.That(File.Exists(fixture.Paths.JournalPath)).IsFalse();
    }

    [Test]
    public async Task DefaultConflictsWhenCredentialRemovedByAnotherProcess(CancellationToken ct)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "a.localhost"), ("b", "b.localhost"));
        using var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a"), Runtime("b")],
            TwoAccounts,
            TwoHostnames);
        byte[] configBefore = await File.ReadAllBytesAsync(fixture.Paths.ConfigPath, ct);
        await File.WriteAllTextAsync(fixture.Paths.CredentialsPath, Credentials("a", ("a", "ghu_a", null)), ct);
        AccountManagementException? caught = await CaptureAsync(() =>
            fixture.Registry.SetDefaultAccountAsync(new AccountRegistryDefaultRequest("b"), ct));
        await Assert.That(caught?.Status).IsEqualTo(409);
        await Assert.That(caught?.Message).IsEqualTo(AccountRegistry.RoutingConflictMessage);
        await Assert.That((await File.ReadAllBytesAsync(fixture.Paths.ConfigPath, ct)).SequenceEqual(configBefore)).IsTrue();
        await Assert.That(File.Exists(fixture.Paths.JournalPath)).IsFalse();
        await Assert.That(fixture.Publishes).IsEmpty();
    }

    [Test]
    public async Task BeginJournalFailureMapsToOperationFailure(CancellationToken ct)
    {
        (DashboardAccountFixture addFixture, AccountRuntime addRuntime) = AddFixture();
        using (addFixture)
        {
            addFixture.Store.CreateFailure = path => path.EndsWith(
                AccountManagementPaths.JournalFileName,
                StringComparison.Ordinal)
                ? new IOException("journal create failed")
                : null;
            AccountManagementException? add = await CaptureAsync(() =>
                addFixture.Registry.AddAccountAsync(AddRequest(), addRuntime, cancellationToken: ct));
            await Assert.That(add?.Status).IsEqualTo(500);
            await Assert.That(add?.Message).IsEqualTo(AccountRegistry.AddFailureMessage);
            await Assert.That(add?.InnerException).IsTypeOf<IOException>();
            await Assert.That(addFixture.Publishes).IsEmpty();
            await Assert.That(File.Exists(addFixture.Paths.JournalPath)).IsFalse();
        }

        CompiledAccountRouting routing = Routing("a", ("a", "a.localhost"), ("b", "b.localhost"));
        using (var removeFixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a"), Runtime("b")],
            TwoAccounts,
            TwoHostnames))
        {
            removeFixture.Store.CreateFailure = path => path.EndsWith(
                AccountManagementPaths.JournalFileName,
                StringComparison.Ordinal)
                ? new IOException("journal create failed")
                : null;
            AccountManagementException? remove = await CaptureAsync(() =>
                removeFixture.Registry.RemoveAccountAsync(new AccountRegistryRemoveRequest("b"), ct));
            await Assert.That(remove?.Status).IsEqualTo(500);
            await Assert.That(remove?.Message).IsEqualTo(AccountRegistry.RemoveFailureMessage);
            await Assert.That(removeFixture.Publishes).IsEmpty();
        }

        using (var defaultFixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a"), Runtime("b")],
            TwoAccounts,
            TwoHostnames))
        {
            defaultFixture.Store.CreateFailure = path => path.EndsWith(
                AccountManagementPaths.JournalFileName,
                StringComparison.Ordinal)
                ? new IOException("journal create failed")
                : null;
            AccountManagementException? defaultChange = await CaptureAsync(() =>
                defaultFixture.Registry.SetDefaultAccountAsync(new AccountRegistryDefaultRequest("b"), ct));
            await Assert.That(defaultChange?.Status).IsEqualTo(500);
            await Assert.That(defaultChange?.Message).IsEqualTo(AccountRegistry.DefaultFailureMessage);
            await Assert.That(defaultFixture.Publishes).IsEmpty();
        }

        using (var conflictFixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a"), Runtime("b")],
            TwoAccounts,
            TwoHostnames))
        {
            await File.WriteAllTextAsync(conflictFixture.Paths.JournalPath, "{}", ct);
            AccountManagementException? conflict = await CaptureAsync(() =>
                conflictFixture.Registry.RemoveAccountAsync(new AccountRegistryRemoveRequest("b"), ct));
            await Assert.That(conflict?.Status).IsEqualTo(409);
            await Assert.That(conflict?.Message).IsEqualTo(
                $"Cannot start account management update while an unfinished account management transaction exists at {conflictFixture.Paths.JournalPath}.");
            await Assert.That(conflict?.InnerException).IsNull();
        }
    }

    [Test]
    public async Task CancelledRequestTokenDoesNotCancelJournaledMutations(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, AccountRuntime runtime) = AddFixture();
        using (fixture)
        {
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            await fixture.Registry.AddAccountAsync(AddRequest(), runtime, cancellationToken: cancelled.Token);
            await fixture.Registry.RemoveAccountAsync(new AccountRegistryRemoveRequest("c"), cancelled.Token);
            AccountRoutingSummary summary = await fixture.Registry.SetDefaultAccountAsync(
                new AccountRegistryDefaultRequest("b"),
                cancelled.Token);
            await Assert.That(summary.DefaultAccount).IsEqualTo("b");
            await Assert.That(File.Exists(fixture.Paths.JournalPath)).IsFalse();
            await Assert.That(fixture.Publishes.Count).IsEqualTo(3);
            GitHubCredentialSnapshot? snapshot = await fixture.TokenStore.ReadAsync(
                fixture.Paths.CredentialsPath,
                null,
                ct);
            await Assert.That(snapshot!.Accounts.ContainsKey("c")).IsFalse();
            await Assert.That(snapshot.Accounts.ContainsKey("b")).IsTrue();
            using JsonDocument document = JsonDocument.Parse(await File.ReadAllTextAsync(fixture.Paths.ConfigPath, ct));
            await Assert.That(document.RootElement.GetProperty("accountRouting").GetProperty("defaultAccount").GetString())
                .IsEqualTo("b");
        }
    }

    private static AccountRuntime RuntimeWithBearer(string name, IUpstreamBearerSource bearer) => new()
    {
        Name = name,
        TargetKind = AccountTargetKind.Github,
        GitHubToken = "ghu_test",
        GitHubApiBaseUrl = new Uri("https://api.test/"),
        Bearer = bearer,
        Catalog = null!,
        Queue = null!,
        Dispatcher = null!,
        Guard = null,
    };

    private sealed class DisposableBearer : IUpstreamBearerSource, IAsyncDisposable
    {
        public int DisposeCount { get; private set; }

        public string? CurrentToken => null;

        public ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            return ValueTask.CompletedTask;
        }
    }
}
