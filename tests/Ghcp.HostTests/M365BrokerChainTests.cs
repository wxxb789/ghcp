using Ghcp.Features.M365BrokerCredential;
using Ghcp.Platform;
using Microsoft.Extensions.Time.Testing;
using static Ghcp.HostTests.FakeM365Broker;

namespace Ghcp.HostTests;

public sealed class M365BrokerChainTests
{
    [Test, Timeout(10_000)]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ConfiguredOrderNotRegistrationOrderAndHealthyFirstDoesNotInstall(bool onlyWinRt, CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var a = new FakeM365Broker("msal", time) { Availability = new(M365AvailabilityKind.Installable) };
        var b = new FakeM365Broker("winrt", time);
        var credential = new M365BrokerCredential([a, b], onlyWinRt ? new(["winrt"]) : M365BrokerOptions.Default, time);

        await Assert.That((await credential.TokenAsync(ct)).Value?.ServingBackend).IsEqualTo("winrt");
        await Assert.That(b.SilentCalls).IsEqualTo(1);
        await Assert.That(a.AvailabilityCalls).IsEqualTo(0);
        await Assert.That(a.InstallCalls).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    [Arguments("not installed")]
    [Arguments("offline")]
    [Arguments("hash rejected")]
    [Arguments("signature rejected")]
    [Arguments("load failed")]
    [Arguments("self-check failed")]
    public async Task ReverseOrderFallsThroughOnceWhenMsalCannotRun(string reason, CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var a = new FakeM365Broker("msal", time) { Availability = new(M365AvailabilityKind.Unavailable, reason) };
        var b = new FakeM365Broker("winrt", time);
        var credential = new M365BrokerCredential([b, a], new(["msal", "winrt"]), time);

        await Assert.That((await credential.TokenAsync(ct)).Value?.ServingBackend).IsEqualTo("winrt");
        await Assert.That(a.AvailabilityCalls).IsEqualTo(1);
        await Assert.That(a.InstallCalls).IsEqualTo(0);
        await Assert.That(a.SilentCalls).IsEqualTo(0);
        await Assert.That(b.AvailabilityCalls).IsEqualTo(1);
        await Assert.That(b.SilentCalls).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    [Arguments(M365FailureClass.Unavailable, false)]
    [Arguments(M365FailureClass.Backend, false)]
    [Arguments(M365FailureClass.Timeout, false)]
    [Arguments(M365FailureClass.InteractionRequired, true)]
    [Arguments(M365FailureClass.NoUniqueAccount, true)]
    [Arguments(M365FailureClass.Cancelled, true)]
    public async Task StopSetDoesNotFallThrough(M365FailureClass kind, bool stop, CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var a = new FakeM365Broker("msal", time);
        var b = new FakeM365Broker("winrt", time);
        if (kind == M365FailureClass.Unavailable)
        {
            b.Availability = new(M365AvailabilityKind.Unavailable, "activation failed");
        }
        else
        {
            b.Acquire = (_, _) => ValueTask.FromResult(M365BrokerResults.Fail<M365BrokerToken>(kind, "test failure"));
        }

        var credential = new M365BrokerCredential([b, a], M365BrokerOptions.Default, time);
        M365BrokerResult<M365BrokerToken> result = await credential.TokenAsync(ct);

        await Assert.That(result.Failure?.Class).IsEqualTo(stop ? kind : null);
        await Assert.That(result.Value?.ServingBackend).IsEqualTo(stop ? null : "msal");
        await Assert.That(a.AvailabilityCalls).IsEqualTo(stop ? 0 : 1);
        await Assert.That(b.SilentCalls).IsEqualTo(kind == M365FailureClass.Unavailable ? 0 : 1);
    }

    [Test, Timeout(10_000)]
    public async Task InstallableIsSkippedAndInstallationIsOneBackgroundFlight(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var installed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allProbing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int probing = 0;
        var a = new FakeM365Broker("msal", time)
        {
            Availability = new(M365AvailabilityKind.Installable, "not installed"),
            Install = async token =>
            {
                started.SetResult();
                await installed.Task.WaitAsync(token);
                return M365BrokerResults.Success(new M365BackendInstallState(M365InstallKind.Installed));
            },
        };
        a.Check = async token =>
        {
            if (Interlocked.Increment(ref probing) == 16)
            {
                allProbing.SetResult();
            }

            await allProbing.Task.WaitAsync(token);
            return a.Availability;
        };
        var b = new FakeM365Broker("winrt", time)
        {
            Acquire = (_, _) => ValueTask.FromResult(
                M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.InteractionRequired, "needs login")),
            SignIn = (_, _, _) => ValueTask.FromResult(
                M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.InteractionRequired, "needs login")),
        };
        var credential = new M365BrokerCredential([a, b], new(["msal", "winrt"]), time);

        Task<M365BrokerResult<M365BrokerToken>>[] requests = Enumerable.Range(0, 16)
            .Select(index => index == 0 ? credential.TokenAsync(ct) : credential.SignInAsync(ct)).ToArray();
        try
        {
            M365BrokerResult<M365BrokerToken>[] outcomes = await Task.WhenAll(requests).WaitAsync(ct);
            await started.Task.WaitAsync(ct);
            await Assert.That(outcomes.All(result => result.Failure?.Class == M365FailureClass.InteractionRequired)).IsTrue();
            await Assert.That(a.InstallCalls).IsEqualTo(1);
            await Assert.That(a.AvailabilityCalls).IsEqualTo(16);
            await Assert.That(a.SilentCalls).IsEqualTo(0);
        }
        finally
        {
            a.Availability = new(M365AvailabilityKind.Ready);
            installed.TrySetResult();
        }

        await Assert.That((await credential.TokenAsync(ct)).Value?.ServingBackend).IsEqualTo("msal");
    }

    [Test, Timeout(10_000)]
    public async Task DisposeCancelsAndDrainsBackgroundInstall(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = new FakeM365Broker("msal", time)
        {
            Availability = new(M365AvailabilityKind.Installable, "not installed"),
            Install = async token =>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, time, token);
                }
                catch (OperationCanceledException)
                {
                    cancelled.TrySetResult();
                    throw;
                }

                return M365BrokerResults.Success(new M365BackendInstallState(M365InstallKind.Installed));
            },
        };
        /*
         * The background install is detached from TokenAsync, so disposal must cancel it and wait
         * boundedly instead of leaving a download running after the command releases the credential.
         */
        var credential = new M365BrokerCredential([a], new(["msal"]), time);

        _ = await credential.TokenAsync(ct);
        await started.Task.WaitAsync(ct);
        credential.Dispose();

        await cancelled.Task.WaitAsync(ct);
        await Assert.That(a.InstallCalls).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task DisposeDoesNotWaitForBackgroundInstallThatIgnoresCancellation(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = new FakeM365Broker("msal", time)
        {
            Availability = new(M365AvailabilityKind.Installable, "not installed"),
            Install = async _ =>
            {
                started.TrySetResult();
                await release.Task;
                completed.TrySetResult();
                return M365BrokerResults.Success(new M365BackendInstallState(M365InstallKind.Installed));
            },
        };
        var credential = new M365BrokerCredential([a], new(["msal"]), time);

        _ = await credential.TokenAsync(ct);
        await started.Task.WaitAsync(ct);
        Task dispose = Task.Run(credential.Dispose, ct);
        bool finished = dispose.Wait(TimeSpan.FromSeconds(1), ct);
        release.SetResult();
        await completed.Task.WaitAsync(ct);
        await dispose.WaitAsync(ct);

        await Assert.That(finished).IsTrue();
    }

    [Test, Timeout(10_000)]
    [Arguments(M365FailureClass.Cancelled)]
    [Arguments(M365FailureClass.Backend)]
    [Arguments(M365FailureClass.Timeout)]
    [Arguments(M365FailureClass.Unavailable)]
    public async Task OnceInteractiveIsCalledItsResultIsFinal(M365FailureClass kind, CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var a = new FakeM365Broker("msal", time);
        var b = new FakeM365Broker("winrt", time)
        {
            SignIn = (_, _, _) => ValueTask.FromResult(M365BrokerResults.Fail<M365BrokerToken>(kind, "sign-in failure")),
        };
        var credential = new M365BrokerCredential([a, b], M365BrokerOptions.Default, time);

        await Assert.That((await credential.SignInAsync(ct)).Failure?.Class).IsEqualTo(kind);
        await Assert.That(a.AvailabilityCalls).IsEqualTo(0);

        b.Availability = new(M365AvailabilityKind.Unavailable);
        await Assert.That((await credential.SignInAsync(ct)).Value?.ServingBackend).IsEqualTo("msal");
        await Assert.That(a.SignInCalls).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task PassCapThatHitsAnInstallableEntryNeverReportsATopLevelInstallable(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var timeouts = new M365BrokerTimeouts(
            TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60));
        var a = new FakeM365Broker("msal", time) { Availability = new(M365AvailabilityKind.Installable, "not installed") };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var b = new FakeM365Broker("winrt", time)
        {
            Check = async _ =>
            {
                entered.TrySetResult();
                await blocked.Task;
                return new(M365AvailabilityKind.Installable, "not installed");
            },
        };
        using var chain = new M365BrokerChain([a, b], time, timeouts, CancellationToken.None);
        try
        {
            Task<M365BrokerResult<M365BrokerToken>> pending =
                chain.TokenAsync(new(["msal", "winrt"]), static () => null, static _ => { }, ct);
            await entered.Task.WaitAsync(ct);
            time.Advance(timeouts.Pass);
            M365BrokerResult<M365BrokerToken> result = await pending.WaitAsync(ct);

            // The pass cap relabels the cancellation it caused, but the installable entry it landed on
            // is never promoted to the top-level class.
            await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
            await Assert.That(result.Failure!.Entries!.Select(entry => entry.Class).ToArray())
                .IsEquivalentTo([M365FailureClass.Installable, M365FailureClass.Timeout]);
        }
        finally
        {
            blocked.TrySetResult();
        }
    }

    [Test, Timeout(10_000)]
    public async Task PassCapFiringAfterACallCancelledItselfNeverClaimsThatCall(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var timeouts = new M365BrokerTimeouts(
            TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60));
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var backend = new FakeM365Broker("msal", time)
        {
            Acquire = (_, _) =>
            {
                entered.Set();
                release.Wait(ct);
                return ValueTask.FromResult(
                    M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Cancelled, "backend cancelled itself"));
            },
        };
        using var chain = new M365BrokerChain([backend], time, timeouts, CancellationToken.None);
        SynchronizationContext? previous = SynchronizationContext.Current;
        var deferred = new DeferredContinuations();
        Task<M365BrokerResult<M365BrokerToken>> pending;
        bool woke;
        try
        {
            SynchronizationContext.SetSynchronizationContext(deferred);
            pending = chain.TokenAsync(
                new(["msal"]), static () => FakeM365Broker.First.HomeAccountId, static _ => { }, ct);
            PumpUntil(() => backend.SilentCalls > 0, deferred, ct);
            entered.Wait(ct);

            // The acquire call records its own cancellation inside itself, then the cap fires while the
            // chain's continuation is still pending: the only window a cap could be seen first.
            // Drain every cleanup continuation queued before the result: once nothing else is running,
            // the next post is this call's caller wake-up, which the gate publishes only after
            // TryCompleteBackend, so the cap cannot overtake a backend result that already settled.
            while (deferred.PumpPending())
            {
            }

            release.Set();
            woke = deferred.WaitForPost();
            time.Advance(timeouts.Pass);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        Drain(pending, deferred);
        M365BrokerResult<M365BrokerToken> result = await pending.WaitAsync(ct);

        // The backend returned its own cancellation before the cap fired, whatever the continuation observed.
        await Assert.That(woke).IsTrue()
            .Because("the caller wake-up must be posted only after the backend result settled the gate");
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Cancelled);
    }

    [Test, Timeout(10_000)]
    [Arguments(M365FailureClass.Installable)]
    [Arguments(M365FailureClass.Backend)]
    public async Task PassCapStoppingTheFallbackAfterARetriableEntryReportsTimeout(
        M365FailureClass firstClass, CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var timeouts = new M365BrokerTimeouts(
            TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60));
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var msal = new FakeM365Broker("msal", time);
        if (firstClass == M365FailureClass.Installable)
        {
            msal.Check = _ =>
            {
                entered.Set();
                release.Wait(ct);
                return ValueTask.FromResult(new M365BackendAvailability(M365AvailabilityKind.Installable, "not installed"));
            };
        }
        else
        {
            msal.Acquire = (_, _) =>
            {
                entered.Set();
                release.Wait(ct);
                return ValueTask.FromResult(M365BrokerResults.Fail<M365BrokerToken>(firstClass, "backend error"));
            };
        }

        var winrt = new FakeM365Broker("winrt", time);
        using var chain = new M365BrokerChain([msal, winrt], time, timeouts, CancellationToken.None);
        SynchronizationContext? previous = SynchronizationContext.Current;
        var deferred = new DeferredContinuations();
        Task<M365BrokerResult<M365BrokerToken>> pending;
        bool posted;
        try
        {
            SynchronizationContext.SetSynchronizationContext(deferred);
            pending = chain.TokenAsync(
                new(["msal", "winrt"]), static () => FakeM365Broker.First.HomeAccountId, static _ => { }, ct);
            if (firstClass == M365FailureClass.Backend)
            {
                PumpUntil(() => msal.SilentCalls > 0, deferred, ct);
            }

            entered.Wait(ct);
            release.Set();
            posted = deferred.WaitForPost();
            time.Advance(timeouts.Pass);
        }
        finally
        {
            release.Set();
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        Drain(pending, deferred);
        M365BrokerResult<M365BrokerToken> result = await pending.WaitAsync(ct);

        // The cap, not the retriable entry, ended the pass, so the class does not depend on where the
        // chain noticed: the untried fallback is what makes this a deadline failure.
        await Assert.That(posted).IsTrue();
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
        await Assert.That(winrt.AvailabilityCalls).IsEqualTo(0);
    }

    /// <summary>Runs every continuation the captured context still holds, so a parked chain finishes.</summary>
    private static void Drain(Task pending, DeferredContinuations deferred)
    {
        while (!pending.IsCompleted && deferred.WaitForPost())
        {
            deferred.Pump();
        }
    }

    /// <summary>Pumps captured continuations until the chain has issued the call the test waits for.</summary>
    private static void PumpUntil(Func<bool> reached, DeferredContinuations deferred, CancellationToken ct)
    {
        while (!reached())
        {
            ct.ThrowIfCancellationRequested();
            if (deferred.WaitForPost(TimeSpan.FromMilliseconds(20)))
            {
                deferred.Pump();
            }
        }
    }

    [Test, Timeout(10_000)]
    public async Task AccountListingThatReportsInstallableIsReportedAsUnavailable(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var a = new FakeM365Broker("msal", time)
        {
            List = _ => ValueTask.FromResult(M365BrokerResults.Fail<IReadOnlyList<M365BrokerAccount>>(
                M365FailureClass.Installable, "listing says an install is required")),
        };
        using var chain = new M365BrokerChain([a], time, M365BrokerTimeouts.Default, CancellationToken.None);

        M365BrokerResult<IReadOnlyList<M365BrokerAccount>> result = await chain.AccountsAsync(new(["msal"]), ct);

        // The caller cannot install, so an installable entry is never the top-level result.
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
        await Assert.That(result.Failure!.Entries!.Single().Class).IsEqualTo(M365FailureClass.Installable);
    }

    [Test, Timeout(10_000)]
    [Arguments(M365FailureClass.Backend)]
    [Arguments(M365FailureClass.Timeout)]
    public async Task HealthSkipEndsAtSixtySecondsWithoutStickiness(M365FailureClass kind, CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var a = new FakeM365Broker("msal", time) { Acquire = (_, _) => ValueTask.FromResult(Token(time.GetUtcNow())) };
        var b = new FakeM365Broker("winrt", time)
        {
            Acquire = (_, _) => ValueTask.FromResult(M365BrokerResults.Fail<M365BrokerToken>(kind, "test failure")),
        };
        var credential = new M365BrokerCredential([a, b], M365BrokerOptions.Default, time);

        await Assert.That((await credential.TokenAsync(ct)).Value?.ServingBackend).IsEqualTo("msal");
        time.Advance(TimeSpan.FromSeconds(59));
        await Assert.That((await credential.TokenAsync(ct)).Value?.ServingBackend).IsEqualTo("msal");
        await Assert.That(b.AvailabilityCalls).IsEqualTo(1);

        b.Acquire = null;
        time.Advance(TimeSpan.FromSeconds(1));
        await Assert.That((await credential.TokenAsync(ct)).Value?.ServingBackend).IsEqualTo("winrt");
        await Assert.That(b.AvailabilityCalls).IsEqualTo(2);
        await Assert.That(a.SilentCalls).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    [Arguments(M365FailureClass.Unavailable, M365FailureClass.Unavailable, M365FailureClass.Unavailable)]
    [Arguments(M365FailureClass.Backend, M365FailureClass.Unavailable, M365FailureClass.Backend)]
    [Arguments(M365FailureClass.Backend, M365FailureClass.Timeout, M365FailureClass.Timeout)]
    [Arguments(M365FailureClass.Backend, M365FailureClass.NoUniqueAccount, M365FailureClass.NoUniqueAccount)]
    [Arguments(M365FailureClass.Timeout, M365FailureClass.Backend, M365FailureClass.Backend)]
    public async Task AggregateReportsEachEntryAndUsesPrecedence(
        M365FailureClass first, M365FailureClass last, M365FailureClass expected, CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var b = new FakeM365Broker("winrt", time) { Acquire = (_, _) => Fail(first) };
        var a = new FakeM365Broker("msal", time) { Acquire = (_, _) => Fail(last) };
        var credential = new M365BrokerCredential([a, b], M365BrokerOptions.Default, time);

        M365BrokerFailure failure = (await credential.TokenAsync(ct)).Failure!;
        await Assert.That(failure.Class).IsEqualTo(expected);
        await Assert.That(failure.Entries!.Select(entry => entry.Backend).ToArray()).IsEquivalentTo(["winrt", "msal"]);
        await Assert.That(failure.Entries!.Select(entry => entry.Class).ToArray()).IsEquivalentTo([first, last]);
        await Assert.That(a.SilentCalls).IsEqualTo(1);
        await Assert.That(b.SilentCalls).IsEqualTo(1);

        static ValueTask<M365BrokerResult<M365BrokerToken>> Fail(M365FailureClass kind) =>
            ValueTask.FromResult(M365BrokerResults.Fail<M365BrokerToken>(kind, "test failure"));
    }

    [Test, Timeout(10_000)]
    public async Task OnlyInstallableBackendIsUnavailable(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var a = new FakeM365Broker("msal", time) { Availability = new(M365AvailabilityKind.Installable) };
        var credential = new M365BrokerCredential([a], new(["msal"]), time);

        M365BrokerFailure failure = (await credential.TokenAsync(ct)).Failure!;
        await Assert.That(failure.Class).IsEqualTo(M365FailureClass.Unavailable);
        await Assert.That(failure.Entries!.Single().Class).IsEqualTo(M365FailureClass.Installable);
    }

    [Test, Timeout(10_000)]
    public async Task PerCallDeadlineCancellationFallsBackWhileCallerCancellationStops(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        var timeouts = M365BrokerTimeouts.Default;
        var a = new FakeM365Broker("msal", time);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var b = new FakeM365Broker("winrt", time)
        {
            // The per-call deadline cancels this backend's own token, so the backend reports the
            // cancellation itself instead of throwing: that is our deadline, not the caller leaving.
            Acquire = async (_, token) =>
            {
                entered.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, time, token);
                }
                catch (OperationCanceledException)
                {
                }

                return M365BrokerResults.Fail<M365BrokerToken>(M365FailureClass.Cancelled, "backend call cancelled");
            },
        };
        var options = new M365BrokerOptions(["winrt", "msal"]);
        using var chain = new M365BrokerChain([b, a], time, timeouts, CancellationToken.None);

        Task<M365BrokerResult<M365BrokerToken>> pending =
            chain.TokenAsync(options, static () => null, static _ => { }, ct);
        await entered.Task.WaitAsync(ct);
        time.Advance(timeouts.Call);
        M365BrokerResult<M365BrokerToken> result = await pending.WaitAsync(ct);

        await Assert.That(result.Value?.ServingBackend).IsEqualTo("msal");
        await Assert.That(b.SilentCalls).IsEqualTo(1);
        await Assert.That(a.SilentCalls).IsEqualTo(1);

        // The first backend stays skipped as unhealthy until the health window expires.
        time.Advance(timeouts.Unhealthy + TimeSpan.FromSeconds(1));
        entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        Task<M365BrokerResult<M365BrokerToken>> cancelled =
            chain.TokenAsync(options, static () => "first.tenant", static _ => { }, cancellation.Token);
        await entered.Task.WaitAsync(ct);
        await cancellation.CancelAsync();
        M365BrokerResult<M365BrokerToken> interrupted = await cancelled.WaitAsync(ct);

        await Assert.That(interrupted.Failure?.Class).IsEqualTo(M365FailureClass.Cancelled);
        await Assert.That(a.SilentCalls).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    [Arguments("")]
    [Arguments("winrt,winrt")]
    [Arguments("wam")]
    [Arguments("WinRT")]
    [Arguments(" winrt")]
    [Arguments("winrt,")]
    public async Task OptionsRejectOrdinallyInvalidOrRepeatedNames(string names, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await Assert.That(new M365BrokerOptions(names.Split(',')).Validate()).IsNotNull();
        await Assert.That(new M365BrokerOptions([]).Validate()).IsNotNull();
        await Assert.That(new M365BrokerOptions(["winrt", "msal"]).Validate()).IsNull();
    }
}
