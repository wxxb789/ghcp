using System.Reflection;
using System.Runtime.Versioning;
using Ghcp.Features.M365BrokerCredential;
using Ghcp.Platform;
using Ghcp.Platform.Windows;
using Microsoft.Extensions.Time.Testing;
using TUnit.Core.Enums;
using static Ghcp.CodecTests.Platform.FakeMsalRuntimeAbi;

namespace Ghcp.CodecTests.Platform;

[SupportedOSPlatform("windows")]
[NotInParallel]
public sealed class MsalRuntimeBrokerTests
{
    private static readonly TimeSpan Call = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SignIn = TimeSpan.FromSeconds(120);

    private static MsalRuntimeM365TokenBroker NewBroker(
        FakeMsalRuntimeAbi abi,
        FakeMsalRuntimeProvisioner provisioner,
        FakeTimeProvider time,
        bool keepStartErrorCookie = false) =>
        new(abi, provisioner, time, Call, SignIn, keepStartErrorCookie);

    private static bool ShutdownDone(MsalRuntimeM365TokenBroker broker) =>
        (bool)typeof(MsalRuntimeM365TokenBroker)
            .GetField("shutdownDone", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(broker)!;

    [Test, Timeout(10_000)]
    public async Task AvailabilityStartsOnceAndDisposeShutsDownOnce(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        var provisioner = new FakeMsalRuntimeProvisioner();
        using (var broker = NewBroker(abi, provisioner, new FakeTimeProvider()))
        {
            await Assert.That((await broker.GetAvailabilityAsync(ct)).Kind).IsEqualTo(M365AvailabilityKind.Ready);
            await Assert.That((await broker.GetAvailabilityAsync(ct)).Kind).IsEqualTo(M365AvailabilityKind.Ready);
            await Assert.That(abi.StartupCalls).IsEqualTo(1);
            await Assert.That(abi.LastPiiEnabled).IsEqualTo(0);
            await Assert.That(abi.ShutdownCalls).IsEqualTo(0);
            // Availability reporting is a read-only probe, never the active acquire.
            await Assert.That(provisioner.CheckCalls).IsEqualTo(2);
            await Assert.That(provisioner.AcquireCalls).IsEqualTo(0);
        }

        await Assert.That(abi.ShutdownCalls).IsEqualTo(1);
        await Assert.That(provisioner.Disposed).IsTrue();
        await Assert.That(abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(abi.LiveErrors).IsEqualTo(0);
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task MissingExportFailsSelfCheckWithoutStartup(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        abi.MissingExports.Add("MSALRUNTIME_GetContext");
        var provisioner = new FakeMsalRuntimeProvisioner();
        using var broker = NewBroker(abi, provisioner, new FakeTimeProvider());
        M365BackendAvailability state = await broker.GetAvailabilityAsync(ct);
        await Assert.That(state.Kind).IsEqualTo(M365AvailabilityKind.Unavailable);
        await Assert.That(state.Cause).Contains("self-check failed: missing export MSALRUNTIME_GetContext");
        await Assert.That(abi.StartupCalls).IsEqualTo(0);
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task StartupFailureIsUnavailableWithDistinctCause(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi { StartupErrorStatus = 6 };
        var provisioner = new FakeMsalRuntimeProvisioner();
        using (var broker = NewBroker(abi, provisioner, new FakeTimeProvider()))
        {
            M365BackendAvailability state = await broker.GetAvailabilityAsync(ct);
            await Assert.That(state.Kind).IsEqualTo(M365AvailabilityKind.Unavailable);
            await Assert.That(state.Cause).Contains("Startup failed: MSALRuntime error status 6");
            await Assert.That(state.Code).IsEqualTo(6);
            await Assert.That(abi.StartupCalls).IsEqualTo(1);
            await Assert.That(abi.SetScopesCalls).IsEqualTo(0);
        }

        await Assert.That(abi.ShutdownCalls).IsEqualTo(0);
        await Assert.That(abi.LiveErrors).IsEqualTo(0);
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task NotInstalledReportsInstallableWithoutNativeCalls(CancellationToken ct)
    {
        string appDirectory = MsalRuntimeTestSupport.NewAppDirectory();
        try
        {
            var abi = new FakeMsalRuntimeAbi();
            var clock = new FakeTimeProvider();
            var provisioner = new MsalRuntimeProvisioner(
                appDirectory, () => throw new InvalidOperationException("no client expected"), clock, abi);
            using var broker = new MsalRuntimeM365TokenBroker(abi, provisioner, clock, Call, SignIn);
            M365BackendAvailability state = await broker.GetAvailabilityAsync(ct);
            await Assert.That(state.Kind).IsEqualTo(M365AvailabilityKind.Installable);
            await Assert.That(state.Cause).IsEqualTo("native library is not installed");
            await Assert.That(broker.GetInstallState().Kind).IsEqualTo(M365InstallKind.NotInstalled);
            await Assert.That(Directory.Exists(Path.Combine(appDirectory, "native"))).IsFalse();
            await Assert.That(abi.StartupCalls).IsEqualTo(0);
            abi.AssertNoCallbackViolations();
        }
        finally
        {
            MsalRuntimeTestSupport.DeleteAppDirectory(appDirectory);
        }
    }

    [Test, Timeout(10_000)]
    public async Task ListsAccountsAndEqualsWinRtAccountShape(CancellationToken ct)
    {
        const string home = "oid.72f988bf-86f1-41af-91ab-2d7cd011db47";
        const string email = "one@example.test";
        const string environment = "login.example.test";
        var abi = new FakeMsalRuntimeAbi
        {
            Accounts = [new TestAccount(home, email, environment)],
        };
        using var broker = NewBroker(abi, new FakeMsalRuntimeProvisioner(), new FakeTimeProvider());
        M365BrokerResult<IReadOnlyList<M365BrokerAccount>> result = await broker.ListAccountsAsync(ct);
        await Assert.That(result.Failure).IsNull();
        await Assert.That(result.Value!.Count).IsEqualTo(1);
        await Assert.That(result.Value![0]).IsEqualTo(new M365BrokerAccount(home, email, environment));

        var winrtLayer = new FakeWinRt
        {
            Accounts =
            [
                FakeWinRt.Account("one", "oid", "72f988bf-86f1-41af-91ab-2d7cd011db47"),
            ],
        };
        using var winrt = new WinRtM365TokenBroker(
            winrtLayer, new FakeTimeProvider(), Call, SignIn);
        M365BrokerResult<IReadOnlyList<M365BrokerAccount>> winrtResult = await winrt.ListAccountsAsync(ct);
        await Assert.That(winrtResult.Value!.Single()).IsEqualTo(result.Value![0]);
        await Assert.That(abi.ReleaseDiscoverResultCalls).IsEqualTo(1);
        await Assert.That(abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(abi.LiveAccounts).IsEqualTo(1);
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task SilentTokenSuccessUsesCachedAccountAndExpiry(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi
        {
            TokenText = "TOKEN-123",
            ExpiresOn = 1797412474,
        };
        using var broker = NewBroker(abi, new FakeMsalRuntimeProvisioner(), new FakeTimeProvider());
        M365BrokerResult<M365BrokerToken> result = await broker.AcquireSilentAsync(abi.Accounts[0].HomeAccountId, ct);
        await Assert.That(result.Failure).IsNull();
        await Assert.That(result.Value!.Value).IsEqualTo("TOKEN-123");
        await Assert.That(result.Value.ExpiresAt).IsEqualTo(DateTimeOffset.FromUnixTimeSeconds(1797412474));
        await Assert.That(abi.ReleaseAuthParametersCalls).IsEqualTo(1);
        await Assert.That(abi.ReleaseAuthResultCalls).IsEqualTo(1);
        await Assert.That(abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(abi.LiveErrors).IsEqualTo(0);
        await Assert.That(abi.LiveResults).IsEqualTo(0);
        await Assert.That(abi.LiveAsyncHandles).IsEqualTo(0);
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task InteractiveWithSelectedAccountUsesAcquireTokenInteractively(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        using var broker = NewBroker(abi, new FakeMsalRuntimeProvisioner(), new FakeTimeProvider());
        IReadOnlyList<M365BrokerAccount> accounts = (await broker.ListAccountsAsync(ct)).Value!;
        nint accountHandle = abi.LiveAccountHandles().Single();
        M365BrokerResult<M365BrokerToken> result = await broker.SignInAsync(accounts[0], null, ct);
        await Assert.That(result.Failure).IsNull();
        await Assert.That(abi.LastInteractiveAccount).IsEqualTo(accountHandle);
        await Assert.That(abi.LastHint).IsNull();
        await Assert.That(abi.AdditionalParameters.SequenceEqual([("prompt", "select_account")])).IsTrue();
        await Assert.That(abi.CancelCalls).IsEqualTo(0);
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task InteractiveWithoutAccountUsesSignInInteractivelyWithHint(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        using var broker = NewBroker(abi, new FakeMsalRuntimeProvisioner(), new FakeTimeProvider());
        M365BrokerResult<M365BrokerToken> result = await broker.SignInAsync(null, "user@example.test", ct);
        await Assert.That(result.Failure).IsNull();
        await Assert.That(abi.LastHint).IsEqualTo("user@example.test");
        await Assert.That(abi.LastWindow).IsEqualTo(0);
        await Assert.That(abi.AdditionalParameters.Count).IsEqualTo(0);
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task StatusMappingCoversEveryResponseStatusAndFallbacksUseCorrectCauses(CancellationToken ct)
    {
        int[] statuses = [.. Enumerable.Range(0, 23), int.MaxValue];
        foreach (int status in statuses)
        {
            var abi = new FakeMsalRuntimeAbi();
            abi.Script(StartKind.AcquireTokenSilently).ResultStatus = status;
            using var broker = NewBroker(abi, new FakeMsalRuntimeProvisioner(), new FakeTimeProvider());
            M365BrokerResult<M365BrokerToken> result = await broker.AcquireSilentAsync(abi.Accounts[0].HomeAccountId, ct);
            M365FailureClass expected = status is 2 or 12 or 13 or 16 or 18
                ? M365FailureClass.InteractionRequired
                : status is 7 or 8 ? M365FailureClass.Cancelled : M365FailureClass.Backend;
            await Assert.That(result.Failure?.Class).IsEqualTo(expected);
            await Assert.That(result.Failure?.Code).IsEqualTo(status);
            await Assert.That(abi.DoubleReleases).IsEqualTo(0);
            await Assert.That(abi.LiveErrors).IsEqualTo(0);
            await Assert.That(abi.LiveResults).IsEqualTo(0);
            await Assert.That(abi.LiveAsyncHandles).IsEqualTo(0);
            abi.AssertNoCallbackViolations();
        }
    }

    [Test, Timeout(10_000)]
    public async Task EmptyAccessTokenIsBackendFailure(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi { TokenText = "" };
        abi.Script(StartKind.AcquireTokenSilently).TokenText = "";
        using var broker = NewBroker(abi, new FakeMsalRuntimeProvisioner(), new FakeTimeProvider());
        M365BrokerResult<M365BrokerToken> result = await broker.AcquireSilentAsync(abi.Accounts[0].HomeAccountId, ct);
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Backend);
        await Assert.That(result.Failure?.Cause).Contains("empty token");
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task AccountCacheBorrowsReusesEvictsOnFailureAndReleasesOnlyAfterLateCompletion(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        var provisioner = new FakeMsalRuntimeProvisioner();
        var clock = new TimerObservingClock();
        const string home = "oid.tenant";
        int shutdownCalls;
        using (var broker = NewBroker(abi, provisioner, clock))
        {
            M365BrokerResult<IReadOnlyList<M365BrokerAccount>> listed = await broker.ListAccountsAsync(ct);
            await Assert.That(listed.Value!.Count).IsEqualTo(1);
            nint first = abi.LiveAccountHandles().Single();
            await Assert.That(abi.ReleaseAccountCalls).IsEqualTo(0);

            for (int index = 0; index < 2; index++)
            {
                M365BrokerResult<M365BrokerToken> hit = await broker.AcquireSilentAsync(home, ct);
                await Assert.That(hit.Failure).IsNull();
                await Assert.That(abi.LastSilentAccount).IsEqualTo(first);
                await Assert.That(abi.ReleaseAccountCalls).IsEqualTo(0);
                await Assert.That(abi.ReleaseDiscoverResultCalls).IsEqualTo(1);
            }

            StartScript script = abi.Script(StartKind.AcquireTokenSilently);
            script.Hold = true;
            var pendingAdded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            abi.PendingAdded = () => pendingAdded.TrySetResult();
            int parametersBefore = abi.ReleaseAuthParametersCalls;
            int asyncBefore = abi.ReleaseAsyncHandleCalls;
            int resultsBefore = abi.ReleaseAuthResultCalls;
            long sequence = clock.TimerSequence;
            Task<M365BrokerResult<M365BrokerToken>> pending = broker.AcquireSilentAsync(home, ct).AsTask();
            await pendingAdded.Task.WaitAsync(ct);
            await clock.WaitForTimerAsync(Call, sequence).WaitAsync(ct);
            nint cookie = abi.PendingCookie(StartKind.AcquireTokenSilently);
            clock.Advance(Call);
            M365BrokerResult<M365BrokerToken> timedOut = await pending.WaitAsync(ct);
            await Assert.That(timedOut.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
            await Assert.That(abi.CancelCalls).IsEqualTo(1);
            await Assert.That(abi.ReleaseAccountCalls).IsEqualTo(0);
            await Assert.That(abi.ReleaseAuthParametersCalls).IsEqualTo(parametersBefore);
            await Assert.That(abi.ReleaseAsyncHandleCalls).IsEqualTo(asyncBefore);
            await Assert.That(abi.ReleaseAuthResultCalls).IsEqualTo(resultsBefore);
            await Assert.That(MsalRuntimeTestSupport.IsGCHandleHeld(cookie)).IsTrue();
            await Assert.That(abi.LiveAccountHandles().SequenceEqual([first])).IsTrue();

            abi.CompletePending(StartKind.AcquireTokenSilently);
            await Assert.That(abi.ReleaseAuthResultCalls).IsEqualTo(resultsBefore + 1);
            await Assert.That(abi.ReleaseAuthParametersCalls).IsEqualTo(parametersBefore + 1);
            await Assert.That(abi.ReleaseAsyncHandleCalls).IsEqualTo(asyncBefore + 1);
            await Assert.That(abi.ReleaseAccountCalls).IsEqualTo(1);
            await Assert.That(abi.LiveAccountHandles().Count).IsEqualTo(0);
            await Assert.That(MsalRuntimeTestSupport.IsGCHandleHeld(cookie)).IsFalse();
            await Assert.That(abi.DoubleReleases).IsEqualTo(0);

            script.Hold = false;
            script.ResultStatus = null;
            M365BrokerResult<M365BrokerToken> recovered = await broker.AcquireSilentAsync(home, ct);
            await Assert.That(recovered.Failure).IsNull();
            nint second = abi.LiveAccountHandles().Single();
            await Assert.That(second).IsNotEqualTo(first);
            await Assert.That(abi.ReleaseAccountCalls).IsEqualTo(1);

            script.ResultStatus = 9;
            M365BrokerResult<M365BrokerToken> failed = await broker.AcquireSilentAsync(home, ct);
            await Assert.That(failed.Failure?.Class).IsEqualTo(M365FailureClass.Backend);
            await Assert.That(abi.ReleaseAccountCalls).IsEqualTo(2);
            await Assert.That(abi.LiveAccountHandles().Count).IsEqualTo(0);

            script.ResultStatus = null;
            await Assert.That((await broker.AcquireSilentAsync(home, ct)).Failure).IsNull();
            nint third = abi.LiveAccountHandles().Single();
            await Assert.That(third).IsNotEqualTo(second);
            await Assert.That(abi.ReleaseAccountCalls).IsEqualTo(2);
            await Assert.That(abi.DoubleReleases).IsEqualTo(0);
            await Assert.That(abi.LiveErrors).IsEqualTo(0);
            await Assert.That(abi.LiveResults).IsEqualTo(0);
        }

        shutdownCalls = abi.ShutdownCalls;
        await Assert.That(shutdownCalls).IsEqualTo(0);
        await Assert.That(abi.ReleaseAccountCalls).IsEqualTo(3);
        await Assert.That(abi.DoubleReleases).IsEqualTo(0);
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task DiscoverAccountsDeadlineIsThirtySecondsAndCancelsPublishedHandle(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        var clock = new TimerObservingClock();
        abi.Script(StartKind.DiscoverAccounts).Hold = true;
        var pendingAdded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        abi.PendingAdded = () => pendingAdded.TrySetResult();
        using var broker = NewBroker(abi, new FakeMsalRuntimeProvisioner(), clock);
        long sequence = clock.TimerSequence;
        Task<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> running = broker.ListAccountsAsync(ct).AsTask();
        await pendingAdded.Task.WaitAsync(ct);
        await clock.WaitForTimerAsync(Call, sequence).WaitAsync(ct);
        nint handle = abi.PendingHandle(StartKind.DiscoverAccounts);
        nint cookie = abi.PendingCookie(StartKind.DiscoverAccounts);
        clock.Advance(Call - TimeSpan.FromTicks(1));
        await Assert.That(running.IsCompleted).IsFalse();
        await Assert.That(abi.CancelCalls).IsEqualTo(0);
        clock.Advance(TimeSpan.FromTicks(1));
        M365BrokerResult<IReadOnlyList<M365BrokerAccount>> result = await running.WaitAsync(ct);
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
        await Assert.That(handle).IsNotEqualTo(0);
        await Assert.That(abi.CancelCalls).IsEqualTo(1);
        await Assert.That(abi.CancelZeroCalls).IsEqualTo(0);
        abi.CompletePending(StartKind.DiscoverAccounts);
        await Assert.That(abi.ReleaseAccountCalls).IsEqualTo(1);
        await Assert.That(abi.ReleaseAsyncHandleCalls).IsEqualTo(1);
        await Assert.That(abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(MsalRuntimeTestSupport.IsGCHandleHeld(cookie)).IsFalse();
        await Assert.That(abi.LiveErrors).IsEqualTo(0);
        await Assert.That(abi.LiveAccounts).IsEqualTo(0);
        await Assert.That(abi.LiveResults).IsEqualTo(0);
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task AcquireTokenSilentlyDeadlineIsThirtySecondsAndCancelsPublishedHandle(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        var clock = new TimerObservingClock();
        using var broker = NewBroker(abi, new FakeMsalRuntimeProvisioner(), clock);
        await broker.ListAccountsAsync(ct);
        int asyncBaseline = abi.ReleaseAsyncHandleCalls;
        abi.Script(StartKind.AcquireTokenSilently).Hold = true;
        var pendingAdded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        abi.PendingAdded = () => pendingAdded.TrySetResult();
        long sequence = clock.TimerSequence;
        Task<M365BrokerResult<M365BrokerToken>> running = broker.AcquireSilentAsync("oid.tenant", ct).AsTask();
        await pendingAdded.Task.WaitAsync(ct);
        await clock.WaitForTimerAsync(Call, sequence).WaitAsync(ct);
        nint cookie = abi.PendingCookie(StartKind.AcquireTokenSilently);
        clock.Advance(Call - TimeSpan.FromTicks(1));
        await Assert.That(running.IsCompleted).IsFalse();
        clock.Advance(TimeSpan.FromTicks(1));
        M365BrokerResult<M365BrokerToken> result = await running.WaitAsync(ct);
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
        await Assert.That(abi.CancelCalls).IsEqualTo(1);
        await Assert.That(abi.CancelZeroCalls).IsEqualTo(0);
        abi.CompletePending(StartKind.AcquireTokenSilently);
        await Assert.That(abi.ReleaseAccountCalls).IsEqualTo(1);
        await Assert.That(abi.ReleaseAsyncHandleCalls).IsEqualTo(asyncBaseline + 1);
        await Assert.That(abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(MsalRuntimeTestSupport.IsGCHandleHeld(cookie)).IsFalse();
        await Assert.That(abi.LiveErrors).IsEqualTo(0);
        await Assert.That(abi.LiveResults).IsEqualTo(0);
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task SignInInteractivelyDeadlineIsOneHundredTwentySecondsAndCancels(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        var clock = new TimerObservingClock();
        abi.Script(StartKind.SignInInteractively).Hold = true;
        var pendingAdded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        abi.PendingAdded = () => pendingAdded.TrySetResult();
        using var broker = NewBroker(abi, new FakeMsalRuntimeProvisioner(), clock);
        long sequence = clock.TimerSequence;
        Task<M365BrokerResult<M365BrokerToken>> running = broker.SignInAsync(null, "hint@example.test", ct).AsTask();
        await pendingAdded.Task.WaitAsync(ct);
        await clock.WaitForTimerAsync(SignIn, sequence).WaitAsync(ct);
        nint cookie = abi.PendingCookie(StartKind.SignInInteractively);
        clock.Advance(SignIn - TimeSpan.FromTicks(1));
        await Assert.That(running.IsCompleted).IsFalse();
        clock.Advance(TimeSpan.FromTicks(1));
        M365BrokerResult<M365BrokerToken> result = await running.WaitAsync(ct);
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
        await Assert.That(abi.CancelCalls).IsEqualTo(1);
        abi.CompletePending(StartKind.SignInInteractively);
        await Assert.That(abi.ReleaseAuthParametersCalls).IsEqualTo(1);
        await Assert.That(abi.ReleaseAsyncHandleCalls).IsEqualTo(1);
        await Assert.That(abi.ReleaseAuthResultCalls).IsEqualTo(1);
        await Assert.That(abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(MsalRuntimeTestSupport.IsGCHandleHeld(cookie)).IsFalse();
        await Assert.That(abi.LiveErrors).IsEqualTo(0);
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task AcquireTokenInteractivelyDeadlineIsOneHundredTwentySecondsAndCancels(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        var clock = new TimerObservingClock();
        using var broker = NewBroker(abi, new FakeMsalRuntimeProvisioner(), clock);
        M365BrokerAccount account = (await broker.ListAccountsAsync(ct)).Value!.Single();
        int asyncBaseline = abi.ReleaseAsyncHandleCalls;
        abi.Script(StartKind.AcquireTokenInteractively).Hold = true;
        var pendingAdded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        abi.PendingAdded = () => pendingAdded.TrySetResult();
        long sequence = clock.TimerSequence;
        Task<M365BrokerResult<M365BrokerToken>> running = broker.SignInAsync(account, null, ct).AsTask();
        await pendingAdded.Task.WaitAsync(ct);
        await clock.WaitForTimerAsync(SignIn, sequence).WaitAsync(ct);
        nint cookie = abi.PendingCookie(StartKind.AcquireTokenInteractively);
        clock.Advance(SignIn - TimeSpan.FromTicks(1));
        await Assert.That(running.IsCompleted).IsFalse();
        clock.Advance(TimeSpan.FromTicks(1));
        M365BrokerResult<M365BrokerToken> result = await running.WaitAsync(ct);
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
        await Assert.That(abi.CancelCalls).IsEqualTo(1);
        abi.CompletePending(StartKind.AcquireTokenInteractively);
        await Assert.That(abi.ReleaseAccountCalls).IsEqualTo(1);
        await Assert.That(abi.ReleaseAuthParametersCalls).IsEqualTo(1);
        await Assert.That(abi.ReleaseAsyncHandleCalls).IsEqualTo(asyncBaseline + 1);
        await Assert.That(abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(MsalRuntimeTestSupport.IsGCHandleHeld(cookie)).IsFalse();
        await Assert.That(abi.LiveErrors).IsEqualTo(0);
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task CredentialPassDeadlineStopsSilentPassAtNinetySeconds(CancellationToken ct)
    {
        var clock = new TimerObservingClock();
        var abi = new FakeMsalRuntimeAbi();
        abi.Script(StartKind.DiscoverAccounts).Hold = true;
        var cancelObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        abi.CancelEntered = () => cancelObserved.TrySetResult();
        var pendingAdded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        abi.PendingAdded = () => pendingAdded.TrySetResult();
        using var msal = NewBroker(abi, new FakeMsalRuntimeProvisioner(), clock);
        var winrt = new FakeDelayedM365Broker("winrt", clock, TimeSpan.FromSeconds(29));
        var credential = new M365BrokerCredential(
            [winrt, msal], new M365BrokerOptions(["winrt", "msal"]), clock,
            new M365BrokerTimeouts(Call, SignIn, TimeSpan.FromSeconds(90), TimeSpan.FromMinutes(1)));
        DateTimeOffset start = clock.GetUtcNow();
        Task<M365BrokerResult<M365BrokerToken>> running = credential.TokenAsync(ct);
        long sequence = 0;
        for (int index = 0; index < 3; index++)
        {
            await clock.WaitForTimerAsync(TimeSpan.FromSeconds(29), sequence).WaitAsync(ct);
            sequence = clock.TimerSequence;
            clock.Advance(TimeSpan.FromSeconds(29));
        }

        await pendingAdded.Task.WaitAsync(ct);
        await Assert.That(clock.GetUtcNow() - start).IsEqualTo(TimeSpan.FromSeconds(87));
        await Assert.That(winrt.AvailabilityCalls).IsEqualTo(1);
        await Assert.That(winrt.ListCalls).IsEqualTo(1);
        await Assert.That(winrt.SilentCalls).IsEqualTo(1);
        clock.Advance(TimeSpan.FromSeconds(3));
        M365BrokerResult<M365BrokerToken> result = await running.WaitAsync(ct);
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
        await Assert.That(clock.GetUtcNow() - start).IsEqualTo(TimeSpan.FromSeconds(90));
        await cancelObserved.Task.WaitAsync(ct);
        await Assert.That(abi.CancelCalls).IsEqualTo(1);
        abi.CompletePending(StartKind.DiscoverAccounts);
        await Assert.That(abi.DoubleReleases).IsEqualTo(0);
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task FourAbandonedCallsDisableUntilRestartAndSkipShutdownOnDispose(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        var clock = new TimerObservingClock();
        var provisioner = new FakeMsalRuntimeProvisioner();
        abi.Script(StartKind.DiscoverAccounts).Hold = true;
        using (var broker = NewBroker(abi, provisioner, clock))
        {
            for (int index = 0; index < 4; index++)
            {
                var pendingAdded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                abi.PendingAdded = () => pendingAdded.TrySetResult();
                long sequence = clock.TimerSequence;
                Task<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> running = broker.ListAccountsAsync(ct).AsTask();
                await pendingAdded.Task.WaitAsync(ct);
                await clock.WaitForTimerAsync(Call, sequence).WaitAsync(ct);
                clock.Advance(Call);
                M365BrokerResult<IReadOnlyList<M365BrokerAccount>> result = await running.WaitAsync(ct);
                await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
            }

            M365BackendAvailability disabled = await broker.GetAvailabilityAsync(ct);
            await Assert.That(disabled.Kind).IsEqualTo(M365AvailabilityKind.Unavailable);
            await Assert.That(disabled.Cause).Contains("abandoned operation limit reached");
            await Assert.That((await broker.ListAccountsAsync(ct)).Failure?.Class)
                .IsEqualTo(M365FailureClass.Unavailable);
            await Assert.That(abi.CancelCalls).IsEqualTo(4);
            await Assert.That(abi.PendingTotal).IsEqualTo(4);
        }

        await Assert.That(provisioner.Disposed).IsTrue();
        await Assert.That(abi.ShutdownCalls).IsEqualTo(0);
        await Assert.That(abi.DoubleReleases).IsEqualTo(0);
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task CancelWhileStartPendingThenDisposeSkipsShutdownWhenCallbackReleasesLastAdmission(
        CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        var provisioner = new FakeMsalRuntimeProvisioner();
        var clock = new FakeTimeProvider();
        StartScript script = abi.Script(StartKind.DiscoverAccounts);
        script.Hold = true;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        script.Entered = entered;
        script.Release = release;
        using var cancellation = new CancellationTokenSource();
        using var broker = NewBroker(abi, provisioner, clock);
        Task<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> running =
            Task.Run(async () => await broker.ListAccountsAsync(cancellation.Token), ct);
        await Task.Run(() => entered.Wait(ct), ct);
        cancellation.Cancel();
        broker.Dispose();
        await Assert.That(abi.ShutdownCalls).IsEqualTo(0);
        release.Set();
        M365BrokerResult<IReadOnlyList<M365BrokerAccount>> result = await running.WaitAsync(ct);
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Cancelled);
        await Assert.That(abi.ShutdownCalls).IsEqualTo(0);
        abi.CompletePending(StartKind.DiscoverAccounts);
        abi.RecordCall("callback-returned");
        await Assert.That(abi.ShutdownCalls).IsEqualTo(0);
        await Assert.That(abi.Calls.Contains("shutdown")).IsFalse();
        await Assert.That(ShutdownDone(broker)).IsTrue();
        broker.Dispose();
        await Assert.That(abi.ShutdownCalls).IsEqualTo(0);
        await Assert.That(provisioner.Disposed).IsTrue();
        await Assert.That(abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(abi.LiveAccounts).IsEqualTo(0);
        await Assert.That(abi.LiveResults).IsEqualTo(0);
        await Assert.That(string.Join(",", abi.Calls)).IsEqualTo(
            "startup,start:DiscoverAccounts,cancel,get-home,get-home,get-user,get-user,get-env,get-env," +
            "release-discover-result,release-async-handle,release-account,callback-returned");
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task DisposeWhileCallerAwaitsCompletesAndDefersShutdownAfterCallback(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        var provisioner = new FakeMsalRuntimeProvisioner();
        var clock = new FakeTimeProvider();
        abi.Script(StartKind.DiscoverAccounts).Hold = true;
        var pendingAdded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        abi.PendingAdded = () => pendingAdded.TrySetResult();
        using var broker = NewBroker(abi, provisioner, clock);
        Task<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> running = broker.ListAccountsAsync(ct).AsTask();
        await pendingAdded.Task.WaitAsync(ct);
        broker.Dispose();
        await Assert.That(abi.ShutdownCalls).IsEqualTo(0);
        await Assert.That(running.IsCompleted).IsFalse();
        abi.CompletePending(StartKind.DiscoverAccounts);
        M365BrokerResult<IReadOnlyList<M365BrokerAccount>> result = await running.WaitAsync(ct);
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
        await Assert.That(result.Failure?.Cause).Contains("broker disposed");
        await Assert.That(abi.ShutdownCalls).IsEqualTo(0);
        await Assert.That(abi.ShutdownInCallbackCalls).IsEqualTo(0);
        await Assert.That(ShutdownDone(broker)).IsTrue();
        await Assert.That(provisioner.Disposed).IsTrue();
        await Assert.That(abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(abi.LiveAccounts).IsEqualTo(0);
        await Assert.That(abi.LiveResults).IsEqualTo(0);
        await Assert.That(string.Join(",", abi.Calls)).IsEqualTo(
            "startup,start:DiscoverAccounts,get-home,get-home,get-user,get-user,get-env,get-env," +
            "release-discover-result,release-async-handle,release-account");
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task DeadlineDuringDiscoverDecodeDefersAccountReleaseUntilCallbackReturns(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi
        {
            Accounts =
            [
                new TestAccount("oid.one", "one@example.test", "env.one"),
                new TestAccount("oid.two", "two@example.test", "env.two"),
            ],
        };
        var clock = new TimerObservingClock();
        abi.Script(StartKind.DiscoverAccounts).Hold = true;
        var pendingAdded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        abi.PendingAdded = () => pendingAdded.TrySetResult();
        var userEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var userRelease = new ManualResetEventSlim();
        int userCalls = 0;
        abi.GetUserNameHook = _ =>
        {
            if (Interlocked.Increment(ref userCalls) == 1)
            {
                userEntered.TrySetResult();
                userRelease.Wait(ct);
            }
        };
        using var broker = NewBroker(abi, new FakeMsalRuntimeProvisioner(), clock);
        long sequence = clock.TimerSequence;
        Task<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> running = broker.ListAccountsAsync(ct).AsTask();
        await pendingAdded.Task.WaitAsync(ct);
        await clock.WaitForTimerAsync(Call, sequence).WaitAsync(ct);
        Task callback = Task.Run(() => abi.CompletePending(StartKind.DiscoverAccounts), ct);
        await userEntered.Task.WaitAsync(ct);
        clock.Advance(Call);
        M365BrokerResult<IReadOnlyList<M365BrokerAccount>> result = await running.WaitAsync(ct);
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
        await Assert.That(abi.ReleaseAccountCalls).IsEqualTo(0);
        await Assert.That(abi.LiveAccounts).IsEqualTo(1);
        await Assert.That(abi.Calls.Contains("release-account")).IsFalse();
        userRelease.Set();
        await callback.WaitAsync(ct);
        await Assert.That(abi.ReleaseAccountCalls).IsEqualTo(2);
        await Assert.That(abi.LiveAccounts).IsEqualTo(0);
        await Assert.That(abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(abi.LiveResults).IsEqualTo(0);
        await Assert.That(abi.LiveAsyncHandles).IsEqualTo(0);
        await Assert.That(string.Join(",", abi.Calls)).IsEqualTo(
            "startup,start:DiscoverAccounts,get-home,get-home,get-user,cancel,get-user,get-env,get-env," +
            "get-home,get-home,get-user,get-user,get-env,get-env,release-discover-result,release-async-handle," +
            "release-account,release-account");
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task InlineCallbackInsideStartThenDisposeSkipsShutdownWithoutDeadlock(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        var provisioner = new FakeMsalRuntimeProvisioner();
        using var broker = NewBroker(abi, provisioner, new FakeTimeProvider());
        bool disposedInCallback = false;
        int shutdownDuringDispose = -1;
        abi.GetEnvironmentHook = () =>
        {
            if (!disposedInCallback)
            {
                disposedInCallback = true;
                broker.Dispose();
                shutdownDuringDispose = abi.ShutdownCalls;
                abi.RecordCall("dispose-returned");
            }
        };
        M365BrokerResult<IReadOnlyList<M365BrokerAccount>> result = await broker.ListAccountsAsync(ct);
        await Assert.That(disposedInCallback).IsTrue();
        await Assert.That(shutdownDuringDispose).IsEqualTo(0);
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Unavailable);
        await Assert.That(result.Failure?.Cause).Contains("broker disposed");
        await Assert.That(abi.ShutdownCalls).IsEqualTo(0);
        await Assert.That(ShutdownDone(broker)).IsTrue();
        await Assert.That(provisioner.Disposed).IsTrue();
        await Assert.That(abi.ReleaseAccountCalls).IsEqualTo(1);
        await Assert.That(abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(abi.LiveAccounts).IsEqualTo(0);
        await Assert.That(string.Join(",", abi.Calls)).IsEqualTo(
            "startup,start:DiscoverAccounts,get-home,get-home,get-user,get-user,get-env,dispose-returned," +
            "get-env,release-discover-result,release-async-handle,release-account");
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task DisposeWithNothingPendingShutsDownImmediately(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        var provisioner = new FakeMsalRuntimeProvisioner();
        using var broker = NewBroker(abi, provisioner, new FakeTimeProvider());
        M365BackendAvailability state = await broker.GetAvailabilityAsync(ct);
        await Assert.That(state.Kind).IsEqualTo(M365AvailabilityKind.Ready);
        await Assert.That(abi.ShutdownCalls).IsEqualTo(0);
        broker.Dispose();
        await Assert.That(abi.ShutdownCalls).IsEqualTo(1);
        await Assert.That(provisioner.Disposed).IsTrue();
        broker.Dispose();
        await Assert.That(abi.ShutdownCalls).IsEqualTo(1);
        await Assert.That(string.Join(",", abi.Calls)).IsEqualTo("startup,shutdown");
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task PeerDisposeDoesNotShutdownWhileOtherBrokerHasActiveOperation(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        var provisionerA = new FakeMsalRuntimeProvisioner();
        var provisionerB = new FakeMsalRuntimeProvisioner();
        var clock = new FakeTimeProvider();
        abi.Script(StartKind.DiscoverAccounts).Hold = true;
        var pendingAdded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        abi.PendingAdded = () => pendingAdded.TrySetResult();
        using var brokerA = NewBroker(abi, provisionerA, clock);
        using var brokerB = NewBroker(abi, provisionerB, clock);
        await Assert.That((await brokerA.GetAvailabilityAsync(ct)).Kind).IsEqualTo(M365AvailabilityKind.Ready);
        await Assert.That((await brokerB.GetAvailabilityAsync(ct)).Kind).IsEqualTo(M365AvailabilityKind.Ready);
        Task<M365BrokerResult<IReadOnlyList<M365BrokerAccount>>> running = brokerA.ListAccountsAsync(ct).AsTask();
        await pendingAdded.Task.WaitAsync(ct);

        brokerB.Dispose();

        await Assert.That(abi.ShutdownCalls).IsEqualTo(0);
        abi.CompletePending(StartKind.DiscoverAccounts);
        M365BrokerResult<IReadOnlyList<M365BrokerAccount>> result = await running.WaitAsync(ct);
        await Assert.That(result.Failure).IsNull();
        brokerA.Dispose();
        await Assert.That(abi.ShutdownCalls).IsEqualTo(0);
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task PeerDisposeDoesNotShutdownAfterOtherBrokerObservedCallback(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        var provisionerA = new FakeMsalRuntimeProvisioner();
        var provisionerB = new FakeMsalRuntimeProvisioner();
        var clock = new FakeTimeProvider();
        using var brokerA = NewBroker(abi, provisionerA, clock);
        using var brokerB = NewBroker(abi, provisionerB, clock);
        await Assert.That((await brokerA.GetAvailabilityAsync(ct)).Kind).IsEqualTo(M365AvailabilityKind.Ready);
        await Assert.That((await brokerB.GetAvailabilityAsync(ct)).Kind).IsEqualTo(M365AvailabilityKind.Ready);
        M365BrokerResult<IReadOnlyList<M365BrokerAccount>> listed = await brokerA.ListAccountsAsync(ct);
        await Assert.That(listed.Failure).IsNull();

        brokerB.Dispose();

        await Assert.That(abi.ShutdownCalls).IsEqualTo(0);
        brokerA.Dispose();
        await Assert.That(abi.ShutdownCalls).IsEqualTo(0);
        abi.AssertNoCallbackViolations();
    }

    [Test, Timeout(10_000)]
    public async Task KeepStartErrorCookieNeverShutsDownEvenAfterLateCallback(CancellationToken ct)
    {
        var abi = new FakeMsalRuntimeAbi();
        var provisioner = new FakeMsalRuntimeProvisioner();
        abi.Script(StartKind.DiscoverAccounts).ErrorStatus = 6;
        abi.Script(StartKind.DiscoverAccounts).Hold = true;
        using var broker = NewBroker(abi, provisioner, new FakeTimeProvider());
        M365BrokerResult<IReadOnlyList<M365BrokerAccount>> result = await broker.ListAccountsAsync(ct);
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Backend);
        broker.Dispose();
        await Assert.That(abi.ShutdownCalls).IsEqualTo(0);
        abi.CompletePending(StartKind.DiscoverAccounts);
        await Assert.That(abi.ShutdownCalls).IsEqualTo(0);
        await Assert.That(abi.ShutdownInCallbackCalls).IsEqualTo(0);
        await Assert.That(ShutdownDone(broker)).IsTrue();
        await Assert.That(abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(abi.LiveAccounts).IsEqualTo(0);
        await Assert.That(abi.LiveResults).IsEqualTo(0);
        await Assert.That(abi.LiveAsyncHandles).IsEqualTo(0);
        await Assert.That(string.Join(",", abi.Calls)).IsEqualTo(
            "startup,start:DiscoverAccounts,release-async-handle,release-discover-result");
        abi.AssertNoCallbackViolations();
    }
}
