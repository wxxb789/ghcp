using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.DashboardAccounts;
using static Ghcp.CodecTests.DashboardAccountFixture;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardAccountSessionTests
{
    private const string TwoHostnames =
        """{"accountRouting":{"baseHostname":"localhost","defaultAccount":"a","hostnames":{"a.localhost":"a","b.localhost":"b"}}}""";

    private const string TwoAccounts =
        """{"version":1,"activeAccount":"a","accounts":{"a":{"githubToken":"Z2h1X0ZBS0VFX2E="},"b":{"githubToken":"Z2h1X0ZBS0VFX2I="}}}""";

    private static (DashboardAccountFixture Fixture, AccountRegistryAccessor Accessor, ScriptedFlow Flow, AccountAuthenticationOrchestrator Orchestrator)
        CreateFixture(IReadOnlyDictionary<string, Action>? cleanups = null, string configJson = TwoHostnames)
    {
        CompiledAccountRouting routing = Routing("a", ("a", "a.localhost"), ("b", "b.localhost"));
        var fixture = new DashboardAccountFixture(
            routing,
            routingEnabled: true,
            [Runtime("a"), Runtime("b")],
            TwoAccounts,
            configJson,
            cleanups);
        var accessor = new AccountRegistryAccessor();
        accessor.Attach(fixture.Registry);
        var flow = new ScriptedFlow();
        var orchestrator = new AccountAuthenticationOrchestrator(accessor, flow);
        return (fixture, accessor, flow, orchestrator);
    }

    private static AccountDeviceAuthorization Authorization() =>
        new("2026-12-27T00:15:00.000Z", 5, "ABCD-1234", "https://github.com/login/device");

    [Test]
    public async Task BeginReturnsPendingPublicSessionWithAuthorizationFields(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, _, ScriptedFlow flow, AccountAuthenticationOrchestrator orchestrator) = CreateFixture();
        using (fixture)
        {
            PendingFlow start = flow.EnqueuePending();
            AccountAuthenticationSession session = await orchestrator.BeginAddAccountAsync(
                new AccountAuthenticationRequest("work", "work.localhost", " Company.GHE.com "),
                ct);
            await Assert.That(session.State).IsEqualTo("pending");
            await Assert.That(session.AccountName).IsEqualTo("work");
            await Assert.That(session.Hostname).IsEqualTo("work.localhost");
            await Assert.That(Guid.TryParse(session.Id, out _)).IsTrue();
            await Assert.That(session.Authorization).IsEqualTo(start.Authorization);
            await Assert.That(session.Authorization.UserCode).IsEqualTo("ABCD-1234");
            await Assert.That(session.Authorization.PollIntervalSeconds).IsEqualTo(5);
            await Assert.That(session.Authorization.ExpiresAt).IsEqualTo("2026-12-27T00:15:00.000Z");
            await Assert.That(session.Authorization.VerificationUri).IsEqualTo("https://github.com/login/device");
            await Assert.That(session.Message).IsNull();
            await Assert.That(flow.Requests.Single().GheDomain).IsEqualTo("company.ghe.com");
            string[] propertyNames = [.. typeof(AccountAuthenticationSession)
                .GetProperties()
                .Select(static property => property.Name)
                .OrderBy(static name => name, StringComparer.Ordinal)];
            await Assert.That(propertyNames.SequenceEqual(["AccountName", "Authorization", "Hostname", "Id", "Message", "State"]))
                .IsTrue();
            start.Completion.TrySetException(new OperationCanceledException());
            await WaitForAuthenticationAsync(orchestrator, session.Id, ct);
        }
    }

    [Test]
    public async Task CompletionSuccessCommitsInJournalPublishesRegistersCleanupAndSucceeds(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, _, ScriptedFlow flow, AccountAuthenticationOrchestrator orchestrator) = CreateFixture();
        using (fixture)
        {
            int stopped = 0;
            PendingFlow start = flow.EnqueuePending();
            AccountAuthenticationSession pending = await orchestrator.BeginAddAccountAsync(
                new AccountAuthenticationRequest("work", "work.localhost"),
                ct);
            start.Completion.TrySetResult(new AuthenticatedAccount(
                "ghu_FAKE_work",
                Runtime("work"),
                () => stopped++));
            AccountAuthenticationSession settled = await WaitForAuthenticationAsync(orchestrator, pending.Id, ct);
            await Assert.That(settled.State).IsEqualTo("succeeded");
            await Assert.That(settled.Message).IsNull();
            await Assert.That(stopped).IsEqualTo(0);
            await Assert.That(File.Exists(fixture.Paths.JournalPath)).IsFalse();
            await Assert.That(fixture.Registry.GetSnapshot().Accounts.Any(static entry => entry.Name == "work")).IsTrue();
            await Assert.That(fixture.Publishes.Count).IsEqualTo(1);
            await Assert.That(fixture.Publishes[0].JournalPresent).IsTrue();
            await Assert.That(fixture.Registry.GetRoutingSummary().RoutingEnabled).IsTrue();
            await fixture.Registry.RemoveAccountAsync(new AccountRegistryRemoveRequest("work"), ct);
            await Assert.That(stopped).IsEqualTo(1);
        }
    }

    [Test]
    public async Task FailedCompletionReleasesReservations(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, _, ScriptedFlow flow, AccountAuthenticationOrchestrator orchestrator) = CreateFixture();
        using (fixture)
        {
            PendingFlow first = flow.EnqueuePending();
            AccountAuthenticationSession pending = await orchestrator.BeginAddAccountAsync(
                new AccountAuthenticationRequest("work", "work.localhost"),
                ct);
            first.Completion.TrySetException(new InvalidOperationException("auth failed"));
            AccountAuthenticationSession failed = await WaitForAuthenticationAsync(orchestrator, pending.Id, ct);
            await Assert.That(failed.State).IsEqualTo("failed");
            await Assert.That(failed.Message).IsEqualTo(DashboardAccountCases.Session("genericFailure"));
            PendingFlow second = flow.EnqueuePending();
            AccountAuthenticationSession retry = await orchestrator.BeginAddAccountAsync(
                new AccountAuthenticationRequest("work", "work.localhost"),
                ct);
            await Assert.That(retry.State).IsEqualTo("pending");
            second.Completion.TrySetException(new OperationCanceledException());
            await WaitForAuthenticationAsync(orchestrator, retry.Id, ct);
        }
    }

    [Test]
    public async Task CompletionConflict409ExposesConflictMessage(CancellationToken ct)
    {
        const string storedConflict =
            """{"accountRouting":{"baseHostname":"localhost","defaultAccount":"a","hostnames":{"a.localhost":"a","b.localhost":"b","work.localhost":"b"}}}""";
        (DashboardAccountFixture fixture, _, ScriptedFlow flow, AccountAuthenticationOrchestrator orchestrator) =
            CreateFixture(configJson: storedConflict);
        using (fixture)
        {
            byte[] credentialsBefore = await File.ReadAllBytesAsync(fixture.Paths.CredentialsPath, ct);
            PendingFlow start = flow.EnqueuePending();
            AccountAuthenticationSession pending = await orchestrator.BeginAddAccountAsync(
                new AccountAuthenticationRequest("work", "work.localhost"),
                ct);
            start.Completion.TrySetResult(new AuthenticatedAccount("ghu_FAKE_work", Runtime("work"), static () => { }));
            AccountAuthenticationSession failed = await WaitForAuthenticationAsync(orchestrator, pending.Id, ct);
            await Assert.That(failed.State).IsEqualTo("failed");
            await Assert.That(failed.Message).IsEqualTo(AccountRegistry.RoutingConflictMessage);
            await Assert.That((await File.ReadAllBytesAsync(fixture.Paths.CredentialsPath, ct)).SequenceEqual(credentialsBefore)).IsTrue();
            await Assert.That(fixture.Registry.GetSnapshot().Accounts.Count).IsEqualTo(2);
        }
    }

    [Test]
    public async Task CompletionPersistenceFailureStopsRefreshAndFails(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, _, ScriptedFlow flow, AccountAuthenticationOrchestrator orchestrator) = CreateFixture();
        using (fixture)
        {
            int stopped = 0;
            bool writeFailed = false;
            fixture.Store.WriteFailure = path =>
            {
                if (!writeFailed && path == fixture.Paths.ConfigPath)
                {
                    writeFailed = true;
                    return new IOException("routing write failed");
                }

                return null;
            };
            PendingFlow start = flow.EnqueuePending();
            AccountAuthenticationSession pending = await orchestrator.BeginAddAccountAsync(
                new AccountAuthenticationRequest("work", "work.localhost"),
                ct);
            start.Completion.TrySetResult(new AuthenticatedAccount("ghu_FAKE_work", Runtime("work"), () => stopped++));
            AccountAuthenticationSession failed = await WaitForAuthenticationAsync(orchestrator, pending.Id, ct);
            await Assert.That(failed.State).IsEqualTo("failed");
            await Assert.That(failed.Message).IsEqualTo("Account authentication failed.");
            await Assert.That(stopped).IsEqualTo(1);
            await Assert.That(fixture.Registry.GetSnapshot().Accounts.Count).IsEqualTo(2);
            await Assert.That(File.Exists(fixture.Paths.JournalPath)).IsFalse();
        }
    }

    [Test]
    public async Task CompletionAfterStopStopsRefreshAndRejects(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, _, ScriptedFlow flow, AccountAuthenticationOrchestrator orchestrator) = CreateFixture();
        using (fixture)
        {
            int stopped = 0;
            PendingFlow start = flow.EnqueuePending();
            AccountAuthenticationSession pending = await orchestrator.BeginAddAccountAsync(
                new AccountAuthenticationRequest("work", "work.localhost"),
                ct);
            Task stopTask = orchestrator.StopAsync();
            await Assert.That(flow.Tokens.Single().IsCancellationRequested).IsTrue();
            await Assert.That(stopTask.IsCompleted).IsFalse();
            start.Completion.TrySetResult(new AuthenticatedAccount("ghu_FAKE_work", Runtime("work"), () => stopped++));
            await stopTask;
            AccountAuthenticationSession settled = orchestrator.GetAuthenticationSession(pending.Id)!;
            await Assert.That(settled.State).IsEqualTo("failed");
            await Assert.That(settled.Message).IsEqualTo("Account authentication failed.");
            await Assert.That(stopped).IsEqualTo(1);
            await Assert.That(fixture.Registry.GetSnapshot().Accounts.Count).IsEqualTo(2);
            AccountManagementException? rejected = await CaptureAsync(() =>
                orchestrator.BeginAddAccountAsync(new AccountAuthenticationRequest("other", "other.localhost"), ct));
            await Assert.That(rejected?.Status).IsEqualTo(503);
            await Assert.That(rejected?.Message).IsEqualTo("Account management is shutting down.");
        }
    }

    [Test]
    public async Task ThirtyTwoPendingAllowedAndThirtyThirdIs429(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, _, ScriptedFlow flow, AccountAuthenticationOrchestrator orchestrator) = CreateFixture();
        using (fixture)
        {
            var starts = new List<PendingFlow>();
            int cap = DashboardAccountCases.SessionCap;
            for (int index = 0; index < cap; index++)
            {
                PendingFlow start = flow.EnqueuePending();
                starts.Add(start);
                AccountAuthenticationSession session = await orchestrator.BeginAddAccountAsync(
                    new AccountAuthenticationRequest(
                        $"work{index}",
                        $"work{index}.localhost"),
                    ct);
                await Assert.That(session.State).IsEqualTo("pending");
            }

            AccountManagementException? capped = await CaptureAsync(() =>
                orchestrator.BeginAddAccountAsync(
                    new AccountAuthenticationRequest("overflow", "overflow.localhost"),
                    ct));
            await Assert.That(capped?.Status).IsEqualTo(429);
            await Assert.That(capped?.Message).IsEqualTo(DashboardAccountCases.Session("tooMany"));
            foreach (PendingFlow start in starts)
            {
                start.Completion.TrySetException(new OperationCanceledException());
            }

            await orchestrator.StopAsync();
        }
    }

    [Test]
    public async Task CompletedSessionsPrunedBefore429(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, _, ScriptedFlow flow, AccountAuthenticationOrchestrator orchestrator) = CreateFixture();
        using (fixture)
        {
            var ids = new List<string>();
            for (int index = 0; index < 32; index++)
            {
                PendingFlow start = flow.EnqueuePending();
                AccountAuthenticationSession pending = await orchestrator.BeginAddAccountAsync(
                    new AccountAuthenticationRequest($"work{index}", $"work{index}.localhost"),
                    ct);
                ids.Add(pending.Id);
                start.Completion.TrySetException(new InvalidOperationException("failed"));
                await WaitForAuthenticationAsync(orchestrator, pending.Id, ct);
            }

            PendingFlow next = flow.EnqueuePending();
            AccountAuthenticationSession allowed = await orchestrator.BeginAddAccountAsync(
                new AccountAuthenticationRequest("overflow", "overflow.localhost"),
                ct);
            await Assert.That(allowed.State).IsEqualTo("pending");
            await Assert.That(orchestrator.GetAuthenticationSession(ids[0])).IsNull();
            await Assert.That(orchestrator.GetAuthenticationSession(ids[1])).IsNotNull();
            next.Completion.TrySetException(new OperationCanceledException());
            await WaitForAuthenticationAsync(orchestrator, allowed.Id, ct);
            await orchestrator.StopAsync();
        }
    }

    [Test]
    public async Task BeginFlowFailure502ReleasesReservations(CancellationToken ct)
    {
        (DashboardAccountFixture fixture, _, ScriptedFlow flow, AccountAuthenticationOrchestrator orchestrator) = CreateFixture();
        using (fixture)
        {
            flow.BeginFailure = new InvalidOperationException("device code failed");
            AccountManagementException? caught = await CaptureAsync(() =>
                orchestrator.BeginAddAccountAsync(
                    new AccountAuthenticationRequest("work", "work.localhost"),
                    ct));
            await Assert.That(caught?.Status).IsEqualTo(502);
            await Assert.That(caught?.Message).IsEqualTo(DashboardAccountCases.Session("startFailure"));
            flow.BeginFailure = null;
            PendingFlow start = flow.EnqueuePending();
            AccountAuthenticationSession retry = await orchestrator.BeginAddAccountAsync(
                new AccountAuthenticationRequest("work", "work.localhost"),
                ct);
            await Assert.That(retry.State).IsEqualTo("pending");
            start.Completion.TrySetException(new OperationCanceledException());
            await WaitForAuthenticationAsync(orchestrator, retry.Id, ct);
        }
    }

    [Test]
    public async Task StopAbortsPendingAwaitsSettledTailCleansRefreshMapRejectsNewBegin(CancellationToken ct)
    {
        int cleanups = 0;
        var cleanupMap = new Dictionary<string, Action>(StringComparer.Ordinal)
        {
            ["a"] = () => cleanups++,
        };
        (DashboardAccountFixture fixture, _, ScriptedFlow flow, AccountAuthenticationOrchestrator orchestrator) =
            CreateFixture(cleanupMap);
        using (fixture)
        {
            PendingFlow start = flow.EnqueuePending();
            AccountAuthenticationSession pending = await orchestrator.BeginAddAccountAsync(
                new AccountAuthenticationRequest("work", "work.localhost"),
                ct);
            Task stopTask = orchestrator.StopAsync();
            await Assert.That(flow.Tokens.Single().IsCancellationRequested).IsTrue();
            await Assert.That(stopTask.IsCompleted).IsFalse();
            start.Completion.TrySetException(new OperationCanceledException());
            await stopTask;
            await Assert.That(cleanups).IsEqualTo(1);
            AccountAuthenticationSession? settled = orchestrator.GetAuthenticationSession(pending.Id);
            await Assert.That(settled?.State).IsEqualTo("failed");
            AccountManagementException? rejected = await CaptureAsync(() =>
                orchestrator.BeginAddAccountAsync(new AccountAuthenticationRequest("other", "other.localhost"), ct));
            await Assert.That(rejected?.Status).IsEqualTo(503);
            await Assert.That(rejected?.Message).IsEqualTo("Account management is shutting down.");
            await orchestrator.StopAsync();
            await Assert.That(cleanups).IsEqualTo(1);
        }
    }

    private static async Task<AccountAuthenticationSession> WaitForAuthenticationAsync(
        AccountAuthenticationOrchestrator orchestrator,
        string id,
        CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            AccountAuthenticationSession? session = orchestrator.GetAuthenticationSession(id);
            if (session is null)
            {
                throw new InvalidOperationException("Authentication session was not found.");
            }

            if (!string.Equals(session.State, "pending", StringComparison.Ordinal))
            {
                return session;
            }

            await Task.Yield();
        }
    }

    private sealed class ScriptedFlow : IAccountAuthenticationFlow
    {
        private readonly Queue<AccountAuthenticationStart> _starts = new();

        public List<AccountAuthenticationStartRequest> Requests { get; } = [];

        public List<CancellationToken> Tokens { get; } = [];

        public Exception? BeginFailure { get; set; }

        public PendingFlow EnqueuePending()
        {
            var completion = new TaskCompletionSource<AuthenticatedAccount>(TaskCreationOptions.RunContinuationsAsynchronously);
            var start = new AccountAuthenticationStart(Authorization(), completion.Task);
            _starts.Enqueue(start);
            return new PendingFlow(start, completion);
        }

        public Task<AccountAuthenticationStart> BeginAsync(
            AccountAuthenticationStartRequest request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Tokens.Add(cancellationToken);
            if (BeginFailure is not null)
            {
                return Task.FromException<AccountAuthenticationStart>(BeginFailure);
            }

            if (_starts.Count == 0)
            {
                throw new InvalidOperationException("No scripted authentication start remains.");
            }

            return Task.FromResult(_starts.Dequeue());
        }
    }

    private sealed record PendingFlow(
        AccountAuthenticationStart Start,
        TaskCompletionSource<AuthenticatedAccount> Completion)
    {
        public AccountDeviceAuthorization Authorization => Start.Authorization;
    }
}
