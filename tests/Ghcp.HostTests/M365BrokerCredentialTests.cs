using Ghcp.Features.M365BrokerCredential;
using Ghcp.Platform;
using Microsoft.Extensions.Time.Testing;
using static Ghcp.HostTests.FakeM365Broker;

namespace Ghcp.HostTests;

public sealed class M365BrokerCredentialTests
{
    private const string Tenant = "72f988bf-86f1-41af-91ab-2d7cd011db47";
    private static readonly M365BrokerAccount TenantAccount = new(
        "tenant-account." + Tenant, "tenant@example.test", "example.test");

    [Test, Timeout(10_000)]
    [Arguments("FIRST@example.test", "second.tenant", "tenant@example.test", true, "first.tenant")]
    [Arguments(null, "second.tenant", "tenant@example.test", true, "second.tenant")]
    [Arguments(null, null, "SECOND@example.test", true, "second.tenant")]
    [Arguments(null, null, null, true, "tenant")]
    [Arguments(null, null, null, false, "first.tenant")]
    [Arguments(null, null, "first.tenant", false, null)]
    [Arguments("FIRST.tenant", null, null, false, null)]
    public async Task SelectorPrecedenceAndMatchKind(
        string? flag, string? configured, string? upn, bool tenant, string? expected, CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var b = new FakeM365Broker("winrt", time)
        {
            Accounts = tenant ? [First, Second, TenantAccount] : [First],
        };
        var credential = new M365BrokerCredential([b], new(["winrt"], flag, configured, upn), time);

        M365BrokerResult<M365BrokerToken> result = await credential.TokenAsync(ct);
        await Assert.That(result.Failure?.Class).IsEqualTo(expected is null ? M365FailureClass.NoUniqueAccount : null);
        await Assert.That(b.LastSilentId).IsEqualTo(expected == "tenant" ? TenantAccount.HomeAccountId : expected);
    }

    [Test, Timeout(10_000)]
    [Arguments("empty")]
    [Arguments("two matches")]
    [Arguments("no tenant")]
    [Arguments("two tenant")]
    public async Task NoUniqueAccountDoesNotChooseAnArbitraryAccount(string scenario, CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var b = new FakeM365Broker("winrt", time)
        {
            Accounts = scenario switch
            {
                "empty" => [],
                "two matches" => [First, Second with { Username = First.Username }],
                "two tenant" => [First, TenantAccount, TenantAccount with { HomeAccountId = "another." + Tenant }],
                _ => [First, Second],
            },
        };
        var credential = new M365BrokerCredential([b],
            new(["winrt"], scenario == "two matches" ? First.Username : null), time);

        await Assert.That((await credential.TokenAsync(ct)).Failure?.Class).IsEqualTo(M365FailureClass.NoUniqueAccount);
        await Assert.That(b.SilentCalls).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task FallbackMustUsePinnedIdentityEvenWithDivergingLists(bool available, CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var b = new FakeM365Broker("winrt", time)
        {
            Acquire = (_, _) => ValueTask.FromResult(M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Backend, "test")),
        };
        var a = new FakeM365Broker("msal", time) { Accounts = available ? [Second, First] : [Second] };
        var credential = new M365BrokerCredential([a, b], M365BrokerOptions.Default, time);

        M365BrokerResult<M365BrokerToken> result = await credential.TokenAsync(ct);
        await Assert.That(a.ListCalls).IsEqualTo(0);
        await Assert.That(a.LastSilentId).IsEqualTo(First.HomeAccountId);
        await Assert.That(result.Failure?.Class).IsEqualTo(available ? null : M365FailureClass.NoUniqueAccount);
        await Assert.That(result.Value?.ServingBackend).IsEqualTo(available ? "msal" : null);
    }

    [Test, Timeout(10_000)]
    [Arguments(M365FailureClass.Backend, false)]
    [Arguments(M365FailureClass.Backend, true)]
    [Arguments(M365FailureClass.Timeout, false)]
    [Arguments(M365FailureClass.Timeout, true)]
    public async Task ListingFailureBeforePinUsesFallbackSelectionAndRecoveredBackendHonorsPin(
        M365FailureClass failure, bool available, CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var b = new FakeM365Broker("winrt", time)
        {
            List = _ => ValueTask.FromResult(
                M365BrokerResults.Fail<IReadOnlyList<M365BrokerAccount>>(failure, "listing failed")),
        };
        var a = new FakeM365Broker("msal", time) { Accounts = [Second, First] };
        var credential = new M365BrokerCredential([a, b],
            new(["winrt", "msal"], First.Username, Second.HomeAccountId), time);

        M365BrokerResult<M365BrokerToken> initial = await credential.TokenAsync(ct);
        await Assert.That(initial.Value?.ServingBackend).IsEqualTo("msal");
        await Assert.That(b.ListCalls).IsEqualTo(1);
        await Assert.That(b.SilentCalls).IsEqualTo(0);
        await Assert.That(a.ListCalls).IsEqualTo(1);
        await Assert.That(a.LastSilentId).IsEqualTo(First.HomeAccountId);

        b.List = null;
        b.Accounts = available ? [Second, First] : [Second];
        time.Advance(TimeSpan.FromHours(1));

        M365BrokerResult<M365BrokerToken> recovered = await credential.TokenAsync(ct);
        await Assert.That(b.ListCalls).IsEqualTo(1);
        await Assert.That(b.LastSilentId).IsEqualTo(First.HomeAccountId);
        await Assert.That(a.SilentCalls).IsEqualTo(1);
        await Assert.That(recovered.Failure?.Class).IsEqualTo(available ? null : M365FailureClass.NoUniqueAccount);
        await Assert.That(recovered.Value?.ServingBackend).IsEqualTo(available ? "winrt" : null);
    }

    [Test, Timeout(10_000)]
    public async Task OnlyAnEffectiveSelectorChangeOrSuccessfulSignInClearsPinAndCache(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var b = new FakeM365Broker("winrt", time) { Acquire = (_, _) => ValueTask.FromResult(Token(time.GetUtcNow())) };
        var a = new FakeM365Broker("msal", time) { Accounts = [First, Second] };
        var credential = new M365BrokerCredential([a, b], M365BrokerOptions.Default, time);

        await Assert.That((await credential.TokenAsync(ct)).Value?.ServingBackend).IsEqualTo("winrt");
        credential.UpdateOptions(new(["msal", "winrt"]));
        await Assert.That((await credential.TokenAsync(ct)).Value?.ServingBackend).IsEqualTo("msal");
        await Assert.That(a.LastSilentId).IsEqualTo(First.HomeAccountId);
        await Assert.That(a.ListCalls).IsEqualTo(0);

        credential.UpdateOptions(new(["msal", "winrt"], Account: Second.Username));
        await Assert.That((await credential.TokenAsync(ct)).Value?.ServingBackend).IsEqualTo("msal");
        await Assert.That(a.LastSilentId).IsEqualTo(Second.HomeAccountId);
        await Assert.That(a.ListCalls).IsEqualTo(1);

        a.SignIn = (_, _, _) => ValueTask.FromResult(M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Cancelled, "test"));
        await Assert.That((await credential.SignInAsync(ct)).Failure?.Class).IsEqualTo(M365FailureClass.Cancelled);
        await Assert.That((await credential.TokenAsync(ct)).Value?.ServingBackend).IsEqualTo("msal");
        await Assert.That(a.SilentCalls).IsEqualTo(2);

        a.SignIn = null;
        a.Accounts = [First with { Username = Second.Username }];
        await Assert.That((await credential.SignInAsync(ct)).Value?.ServingBackend).IsEqualTo("msal");
        await Assert.That((await credential.TokenAsync(ct)).Value?.ServingBackend).IsEqualTo("msal");
        await Assert.That(a.LastSilentId).IsEqualTo(First.HomeAccountId);
        await Assert.That(a.SilentCalls).IsEqualTo(3);
    }

    [Test, Timeout(10_000)]
    [Arguments("first@example.test", true, null)]
    [Arguments("missing@example.test", false, "missing@example.test")]
    [Arguments("missing", false, null)]
    public async Task InteractiveArgumentsUseSelectedAccountOrOnlyAnAtHint(
        string selector, bool matched, string? expectedHint, CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var b = new FakeM365Broker("winrt", time);
        var credential = new M365BrokerCredential([b], new(["winrt"], selector), time);

        await Assert.That((await credential.SignInAsync(ct)).Value?.ServingBackend).IsEqualTo("winrt");
        await Assert.That(b.LastSignInAccount).IsEqualTo(matched ? First : null);
        await Assert.That(b.LastHint).IsEqualTo(expectedHint);
    }

    [Test, Timeout(10_000)]
    public async Task CacheSkewAndThirtyTwoWaitersShareAFlight(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var signal = new TaskCompletionSource<M365BrokerResult<M365BrokerToken>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var b = new FakeM365Broker("winrt", time) { Acquire = (_, _) => new(signal.Task) };
        var credential = new M365BrokerCredential([b], new(["winrt"]), time);
        Task<M365BrokerResult<M365BrokerToken>>[] callers = Enumerable.Range(0, 32)
            .Select(_ => credential.TokenAsync(ct)).ToArray();

        while (b.SilentCalls == 0)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
        }

        int before = b.SilentCalls;
        signal.SetResult(Token(time.GetUtcNow().AddMinutes(10)));
        M365BrokerResult<M365BrokerToken>[] results = await Task.WhenAll(callers).WaitAsync(ct);
        await Assert.That(before).IsEqualTo(1);
        await Assert.That(results.All(result => result.Value == results[0].Value)).IsTrue();

        time.Advance(TimeSpan.FromSeconds(299));
        await Assert.That((await credential.TokenAsync(ct)).Value == results[0].Value).IsTrue();
        time.Advance(TimeSpan.FromSeconds(2));
        b.Acquire = null;
        await Assert.That((await credential.TokenAsync(ct)).Value == results[0].Value).IsFalse();
        await Assert.That(b.SilentCalls).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    [Arguments(30, false)]
    [Arguments(120, true)]
    public async Task DeadlineCancelsExactlyOnceAndReleasesFlight(int seconds, bool interactive, CancellationToken ct)
    {
        var time = new ObservingFakeTimeProvider(DateTimeOffset.UnixEpoch);
        var never = new TaskCompletionSource<M365BrokerResult<M365BrokerToken>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        async ValueTask<M365BrokerResult<M365BrokerToken>> Hang(CancellationToken token)
        {
            using CancellationTokenRegistration registration = token.Register(() =>
            {
                Interlocked.Increment(ref calls);
                cancelled.TrySetResult();
            });
            entered.SetResult();
            return await never.Task.WaitAsync(ct);
        }

        var b = new FakeM365Broker("winrt", time) { Acquire = (_, token) => Hang(token), SignIn = (_, _, token) => Hang(token) };
        var credential = new M365BrokerCredential([b], new(["winrt"]), time,
            M365BrokerTimeouts.Default with { Unhealthy = TimeSpan.Zero });

        Task<M365BrokerResult<M365BrokerToken>> task = interactive ? credential.SignInAsync(ct) : credential.TokenAsync(ct);
        await entered.Task.WaitAsync(ct);
        time.Advance(TimeSpan.FromSeconds(seconds) - TimeSpan.FromMilliseconds(1));
        await Assert.That(task.IsCompleted).IsFalse();
        time.Advance(TimeSpan.FromMilliseconds(1));
        await cancelled.Task.WaitAsync(ct);
        M365BrokerFailure failure = (await task.WaitAsync(ct)).Failure!;
        await Assert.That(failure.Class).IsEqualTo(M365FailureClass.Timeout);
        await Assert.That(calls).IsEqualTo(1);

        b.Acquire = null;
        await Assert.That((await credential.TokenAsync(ct)).Value?.ServingBackend).IsEqualTo("winrt");
        await Assert.That(b.SilentCalls).IsEqualTo(interactive ? 1 : 2);
        never.TrySetResult(Token(time.GetUtcNow()));
    }

    [Test, Timeout(10_000)]
    public async Task PassCapStopsFivePotentialTwentyNineSecondCallsAtNinety(CancellationToken ct)
    {
        var time = new ObservingFakeTimeProvider(DateTimeOffset.UnixEpoch);
        var delay = TimeSpan.FromSeconds(29);
        var b = new FakeM365Broker("winrt", time);
        var a = new FakeM365Broker("msal", time);
        a.Check = b.Check = async token =>
        {
            await Task.Delay(delay, time, token);
            return new(M365AvailabilityKind.Ready);
        };
        b.List = async token =>
        {
            await Task.Delay(delay, time, token);
            return M365BrokerResults.Success<IReadOnlyList<M365BrokerAccount>>([First]);
        };
        b.Acquire = a.Acquire = async (_, token) =>
        {
            await Task.Delay(delay, time, token);
            return M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Backend, "test failure");
        };
        var credential = new M365BrokerCredential([b, a], M365BrokerOptions.Default, time);

        Task<M365BrokerResult<M365BrokerToken>> result = credential.TokenAsync(ct);
        long prior = 0;
        for (int index = 0; index < 4; index++)
        {
            await time.WaitForTimerAsync(delay, prior).WaitAsync(ct);
            prior = time.TimerSequence;
            time.Advance(index == 3 ? TimeSpan.FromSeconds(3) : delay);
        }

        M365BrokerFailure failure = (await result.WaitAsync(ct)).Failure!;
        await Assert.That(time.GetUtcNow()).IsEqualTo(DateTimeOffset.UnixEpoch.AddSeconds(90));
        await Assert.That(failure.Class).IsEqualTo(M365FailureClass.Timeout);
        await Assert.That(failure.Entries!.Count).IsEqualTo(2);
        await Assert.That(a.SilentCalls).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task CancellingOneWaiterDoesNotCancelTheSharedOperation(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var signal = new TaskCompletionSource<M365BrokerResult<M365BrokerToken>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var b = new FakeM365Broker("winrt", time) { Acquire = (_, token) => new(signal.Task.WaitAsync(token)) };
        var credential = new M365BrokerCredential([b], new(["winrt"]), time);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);

        Task<M365BrokerResult<M365BrokerToken>> cancelled = credential.TokenAsync(caller.Token);
        Task<M365BrokerResult<M365BrokerToken>> retained = credential.TokenAsync(ct);
        await caller.CancelAsync();
        await Assert.That((await cancelled).Failure?.Class).IsEqualTo(M365FailureClass.Cancelled);
        await Assert.That(retained.IsCompleted).IsFalse();

        signal.SetResult(Token(time.GetUtcNow()));
        await Assert.That((await retained).Value?.ServingBackend).IsEqualTo("winrt");
        await Assert.That(b.SilentCalls).IsEqualTo(1);
    }
}
