using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Ghcp.Platform;
using Ghcp.Platform.Windows;
using Microsoft.Extensions.Time.Testing;
using TUnit.Core.Enums;
using static Ghcp.CodecTests.Platform.FakeMsalRuntimeAbi;

namespace Ghcp.CodecTests.Platform;

[SupportedOSPlatform("windows")]
[NotInParallel]
public sealed class MsalRuntimeOperationTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    [Arguments(true)]
    [Arguments(false)]
    public async Task StartErrorReleasesOnceImmediatelyForBothAsyncHandleShapes(bool nonZeroHandle, CancellationToken ct)
    {
        var harness = new OperationHarness(StartKind.AcquireTokenSilently);
        harness.Abi.Script(harness.Kind).ErrorStatus = 6;
        harness.Abi.Script(harness.Kind).AsyncHandleZero = !nonZeroHandle;
        M365BrokerResult<string> result = await harness.Run(ct);
        await Assert.That(result.Value).IsNull();
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Backend);
        await Assert.That(harness.ReleaseInputsCalls).IsEqualTo(1);
        await Assert.That(harness.ReleaseRawResultCalls).IsEqualTo(0);
        await Assert.That(harness.Abi.ReleaseAsyncHandleCalls).IsEqualTo(nonZeroHandle ? 1 : 0);
        await Assert.That(harness.Abi.CancelCalls).IsEqualTo(0);
        await Assert.That(harness.Abandonment.Outstanding).IsEqualTo(0);
        await Assert.That(harness.Abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(harness.Abi.LiveErrors).IsEqualTo(0);
        await Assert.That(IsCookieHeld(harness.Cookie)).IsFalse();
        await Assert.That(harness.Count).IsEqualTo(0);
        harness.Abi.AssertNoCallbackViolations();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task InlineCallbackThenStartErrorReturnsStartErrorAndNeverDropsBelowZero(CancellationToken ct)
    {
        var harness = new OperationHarness(StartKind.AcquireTokenSilently);
        StartScript script = harness.Abi.Script(harness.Kind);
        script.ErrorStatus = 6;
        script.InlineOnError = true;
        script.ResultStatus = null;
        M365BrokerResult<string> result = await harness.Run(ct);
        await Assert.That(result.Value).IsNull();
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Backend);
        await Assert.That(harness.ReleaseRawResultCalls).IsEqualTo(1);
        await Assert.That(harness.ReleaseInputsCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.ReleaseAsyncHandleCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(harness.Abi.LiveErrors).IsEqualTo(0);
        await Assert.That(harness.Abi.LiveResults).IsEqualTo(0);
        await Assert.That(harness.Abi.LiveAsyncHandles).IsEqualTo(0);
        await Assert.That(harness.Count).IsEqualTo(0);
        await Assert.That(IsCookieHeld(harness.Cookie)).IsFalse();
        harness.Abi.AssertNoCallbackViolations();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task CallbackInvokedSynchronouslyInsideStartReleasesOnceAfterStartReturns(CancellationToken ct)
    {
        var harness = new OperationHarness(StartKind.AcquireTokenSilently);
        M365BrokerResult<string> result = await harness.Run(ct);
        await Assert.That(result.Value).IsEqualTo("ok");
        await Assert.That(harness.ReleaseRawResultCalls).IsEqualTo(1);
        await Assert.That(harness.ReleaseInputsCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.ReleaseAsyncHandleCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.CancelCalls).IsEqualTo(0);
        await Assert.That(harness.Abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(harness.Abi.LiveResults).IsEqualTo(0);
        await Assert.That(harness.Abi.LiveAsyncHandles).IsEqualTo(0);
        await Assert.That(IsCookieHeld(harness.Cookie)).IsFalse();
        await Assert.That(harness.Count).IsEqualTo(0);
        harness.Abi.AssertNoCallbackViolations();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task CallbackConcurrentWithBlockedCancelReleasesOnceByTimeoutPath(CancellationToken ct)
    {
        var harness = new OperationHarness(StartKind.AcquireTokenSilently);
        harness.Abi.Script(harness.Kind).Hold = true;
        var pendingAdded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancelRelease = new ManualResetEventSlim();
        harness.Abi.PendingAdded = () => pendingAdded.TrySetResult();
        harness.Abi.CancelEntered = () => cancelEntered.TrySetResult();
        harness.Abi.CancelRelease = () => cancelRelease.Wait();
        Task<M365BrokerResult<string>> running = harness.Run(ct);
        await pendingAdded.Task.WaitAsync(ct);
        await harness.Clock.WaitForTimerAsync(Timeout).WaitAsync(ct);
        Task advance = Task.Run(() => harness.Clock.Advance(Timeout), ct);
        nint callback;
        try
        {
            await cancelEntered.Task.WaitAsync(ct);
            callback = harness.Abi.PendingCallback(harness.Kind);
            Task callbackTask = Task.Run(() => harness.Abi.CompletePending(harness.Kind), ct);
            await callbackTask.WaitAsync(ct);
            await Assert.That(harness.ReleaseRawResultCalls).IsEqualTo(1);
            await Assert.That(harness.ReleaseInputsCalls).IsEqualTo(0);
        }
        finally
        {
            cancelRelease.Set();
        }

        await advance.WaitAsync(ct);
        M365BrokerResult<string> result = await running.WaitAsync(ct);
        await Assert.That(callback).IsNotEqualTo(0);
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
        await Assert.That(harness.ReleaseInputsCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.ReleaseAsyncHandleCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.CancelCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(harness.Abandonment.Outstanding).IsEqualTo(0);
        await Assert.That(IsCookieHeld(harness.Cookie)).IsFalse();
        await Assert.That(harness.Count).IsEqualTo(0);
        harness.Abi.AssertNoCallbackViolations();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task TimeoutSkipsCancelWhenPublishedHandleIsZeroAndReleasesLateOnce(CancellationToken ct)
    {
        var harness = new OperationHarness(StartKind.AcquireTokenSilently);
        harness.Abi.Script(harness.Kind).Hold = true;
        harness.Abi.Script(harness.Kind).AsyncHandleZero = true;
        Task<M365BrokerResult<string>> result = harness.Run(ct);
        harness.Clock.Advance(Timeout);
        M365BrokerResult<string> timedOut = await result;
        await Assert.That(timedOut.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
        await Assert.That(harness.Abi.CancelCalls).IsEqualTo(0);
        await Assert.That(harness.Abi.CancelZeroCalls).IsEqualTo(0);
        await Assert.That(harness.Abi.ReleaseAsyncHandleCalls).IsEqualTo(0);
        await Assert.That(harness.ReleaseInputsCalls).IsEqualTo(0);
        await Assert.That(IsCookieHeld(harness.Cookie)).IsTrue();
        harness.Abi.CompletePending(harness.Kind);
        await Assert.That(harness.ReleaseRawResultCalls).IsEqualTo(1);
        await Assert.That(harness.ReleaseInputsCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.ReleaseAsyncHandleCalls).IsEqualTo(0);
        await Assert.That(harness.Abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(harness.Abandonment.Outstanding).IsEqualTo(0);
        await Assert.That(IsCookieHeld(harness.Cookie)).IsFalse();
        harness.Abi.AssertNoCallbackViolations();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task CancelErrorHandleIsReleasedExactlyOnceAndCancelNeverSeesZero(CancellationToken ct)
    {
        var harness = new OperationHarness(StartKind.AcquireTokenSilently);
        harness.Abi.Script(harness.Kind).Hold = true;
        harness.Abi.CancelReturnErrorStatus = 6;
        Task<M365BrokerResult<string>> running = harness.Run(ct);
        harness.Clock.Advance(Timeout);
        M365BrokerResult<string> result = await running.WaitAsync(ct);
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
        await Assert.That(harness.Abi.CancelCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.CancelZeroCalls).IsEqualTo(0);
        await Assert.That(harness.Abi.ReleasedCancelErrors).IsEqualTo(1);
        await Assert.That(harness.Abi.LiveErrors).IsEqualTo(0);
        harness.Abi.CompletePending(harness.Kind);
        await Assert.That(harness.Abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(harness.Abandonment.Outstanding).IsEqualTo(0);
        harness.Abi.AssertNoCallbackViolations();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task TimeoutAfterBothReferencesAreGoneNeverCallsCancel(CancellationToken ct)
    {
        var harness = new OperationHarness(StartKind.AcquireTokenSilently);
        M365BrokerResult<string> result = await harness.Run(ct);
        await Assert.That(result.Value).IsEqualTo("ok");
        harness.Clock.Advance(Timeout + Timeout);
        await Assert.That(harness.Abi.CancelCalls).IsEqualTo(0);
        await Assert.That(harness.ReleaseInputsCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.ReleaseAsyncHandleCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(IsCookieHeld(harness.Cookie)).IsFalse();
        await Assert.That(harness.Count).IsEqualTo(0);
        harness.Abi.AssertNoCallbackViolations();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task DeadlineInAdmissionWindowReturnsCallbackSuccessAndNeverCountsAbandonment(CancellationToken ct)
    {
        var harness = new OperationHarness(StartKind.AcquireTokenSilently);
        harness.Abi.Script(harness.Kind).Hold = true;
        var pendingAdded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Abi.PendingAdded = () => pendingAdded.TrySetResult();
        Task<M365BrokerResult<string>>? running = null;
        harness.ReleaseAdmissionHook = () =>
        {
            // The callback already decoded the success; fire the deadline here, in the window
            // between its last admission release and the publish. The committed outcome must win
            // over the timeout path's Abandon.
            Task.Run(() => harness.Clock.Advance(Timeout), ct).GetAwaiter().GetResult();
            running!.GetAwaiter().GetResult();
        };

        running = harness.Run(ct);
        await pendingAdded.Task.WaitAsync(ct);
        harness.Abi.CompletePending(harness.Kind);
        M365BrokerResult<string> result = await running.WaitAsync(ct);

        await Assert.That(result.Value).IsEqualTo("ok");
        await Assert.That(result.Failure).IsNull();
        await Assert.That(harness.Abandonment.Outstanding).IsEqualTo(0);
        await Assert.That(harness.Abi.CancelCalls).IsEqualTo(0);
        await Assert.That(harness.ReleaseAdmissionCalls).IsEqualTo(1);
        await Assert.That(harness.ReleaseInputsCalls).IsEqualTo(1);
        await Assert.That(harness.ReleaseRawResultCalls).IsEqualTo(1);
        await Assert.That(harness.Count).IsEqualTo(0);
        await Assert.That(IsCookieHeld(harness.Cookie)).IsFalse();
        await Assert.That(harness.Abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(harness.Abi.LiveResults).IsEqualTo(0);
        harness.Abi.AssertNoCallbackViolations();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task DeadlineInAdmissionWindowReturnsDiscoverBatchInsteadOfLeakingIt(CancellationToken ct)
    {
        var batch = new TrackedBatch();
        var harness = new BatchOperationHarness(batch);
        harness.Abi.Script(harness.Kind).Hold = true;
        var pendingAdded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Abi.PendingAdded = () => pendingAdded.TrySetResult();
        Task<M365BrokerResult<TrackedBatch>>? running = null;
        harness.ReleaseAdmissionHook = () =>
        {
            // Same window as the string case, with the discover batch: the caller owns the decoded
            // value, so a Timeout here would drop it without a Dispose (the account handles leak).
            Task.Run(() => harness.Clock.Advance(Timeout), ct).GetAwaiter().GetResult();
            running!.GetAwaiter().GetResult();
        };

        running = harness.Run(ct);
        await pendingAdded.Task.WaitAsync(ct);
        harness.Abi.CompletePending(harness.Kind);
        M365BrokerResult<TrackedBatch> result = await running.WaitAsync(ct);

        await Assert.That(ReferenceEquals(result.Value, batch)).IsTrue();
        await Assert.That(batch.DisposeCalls).IsEqualTo(0);
        await Assert.That(harness.Abandonment.Outstanding).IsEqualTo(0);
        await Assert.That(harness.Abi.CancelCalls).IsEqualTo(0);
        await Assert.That(harness.ReleaseAdmissionCalls).IsEqualTo(1);
        await Assert.That(harness.ReleaseInputsCalls).IsEqualTo(1);
        await Assert.That(harness.Count).IsEqualTo(0);
        await Assert.That(IsCookieHeld(harness.Cookie)).IsFalse();
        result.Value!.Dispose();
        await Assert.That(batch.DisposeCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(harness.Abi.LiveResults).IsEqualTo(0);
        harness.Abi.AssertNoCallbackViolations();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task DeadlineIsArmedAfterTheStartCallReturns(CancellationToken ct)
    {
        var harness = new OperationHarness(StartKind.AcquireTokenSilently);
        StartScript script = harness.Abi.Script(harness.Kind);
        script.Hold = true;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        script.Entered = entered;
        script.Release = release;
        Task<M365BrokerResult<string>> running = Task.Run(() => harness.Run(ct), ct);
        await Task.Run(() => entered.Wait(ct), ct);
        harness.Clock.Advance(Timeout + TimeSpan.FromSeconds(5));
        await Assert.That(running.IsCompleted).IsFalse();
        await Assert.That(harness.Abi.CancelCalls).IsEqualTo(0);
        try
        {
            release.Set();
            await harness.Clock.WaitForTimerAsync(Timeout).WaitAsync(ct);
            harness.Clock.Advance(Timeout);
        }
        finally
        {
            release.Set();
        }

        M365BrokerResult<string> result = await running.WaitAsync(ct);
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
        await Assert.That(harness.Abi.CancelCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.CancelZeroCalls).IsEqualTo(0);
        harness.Abi.CompletePending(harness.Kind);
        await Assert.That(harness.Abandonment.Outstanding).IsEqualTo(0);
        await Assert.That(IsCookieHeld(harness.Cookie)).IsFalse();
        harness.Abi.AssertNoCallbackViolations();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task UnverifiedStartErrorKeepsCookieUntilLateCallbackFreesIt(CancellationToken ct)
    {
        var harness = new OperationHarness(StartKind.AcquireTokenSilently) { KeepStartErrorCookie = true };
        harness.Abi.Script(harness.Kind).ErrorStatus = 6;
        harness.Abi.Script(harness.Kind).Hold = true;
        M365BrokerResult<string> result = await harness.Run(ct);
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Backend);
        await Assert.That(harness.ReleaseInputsCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.ReleaseAsyncHandleCalls).IsEqualTo(1);
        await Assert.That(IsCookieHeld(harness.Cookie)).IsTrue();
        harness.Clock.Advance(TimeSpan.FromMinutes(5));
        await Assert.That(IsCookieHeld(harness.Cookie)).IsTrue();
        await Assert.That(harness.ReleaseRawResultCalls).IsEqualTo(0);
        harness.Abi.CompletePending(harness.Kind);
        await Assert.That(harness.ReleaseRawResultCalls).IsEqualTo(1);
        await Assert.That(harness.ReleaseInputsCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.ReleaseAsyncHandleCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(harness.Abi.LiveErrors).IsEqualTo(0);
        await Assert.That(harness.Abi.LiveResults).IsEqualTo(0);
        await Assert.That(IsCookieHeld(harness.Cookie)).IsFalse();
        harness.Abi.AssertNoCallbackViolations();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task OperationDeadlineCoversSignInSilentlyAsync(CancellationToken ct)
    {
        var harness = new OperationHarness(StartKind.SignInSilently);
        harness.Abi.Script(harness.Kind).Hold = true;
        Task<M365BrokerResult<string>> running = harness.Run(ct);
        harness.Clock.Advance(Timeout - TimeSpan.FromTicks(1));
        await Assert.That(running.IsCompleted).IsFalse();
        harness.Clock.Advance(TimeSpan.FromTicks(1));
        M365BrokerResult<string> result = await running.WaitAsync(ct);
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
        await Assert.That(harness.Abi.CancelCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.CancelZeroCalls).IsEqualTo(0);
        harness.Abi.CompletePending(harness.Kind);
        await Assert.That(harness.Abandonment.Outstanding).IsEqualTo(0);
        harness.Abi.AssertNoCallbackViolations();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task CancellationDuringBlockedStartCountsAbandonmentAndCancelsTheLateHandle(CancellationToken ct)
    {
        var harness = new OperationHarness(StartKind.AcquireTokenSilently);
        StartScript script = harness.Abi.Script(harness.Kind);
        script.Hold = true;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        script.Entered = entered;
        script.Release = release;
        using var cancellation = new CancellationTokenSource();
        Task<M365BrokerResult<string>> running = Task.Run(() => harness.Run(cancellation.Token), ct);
        await Task.Run(() => entered.Wait(ct), ct);

        await cancellation.CancelAsync();

        // The synchronous native start is still blocked, so the abandoned operation stays counted: a
        // stuck start can never escape the abandonment cap, and no handle exists to cancel yet.
        await Assert.That(harness.Abandonment.Outstanding).IsEqualTo(1);
        await Assert.That(harness.Abi.CancelCalls).IsEqualTo(0);

        try
        {
            release.Set();
            M365BrokerResult<string> result = await running.WaitAsync(ct);
            await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Cancelled);
            // The handle the start call produced after the cancellation won is cancelled exactly once.
            await Assert.That(harness.Abi.CancelCalls).IsEqualTo(1);
            await Assert.That(harness.Abi.CancelZeroCalls).IsEqualTo(0);
            harness.Abi.CompletePending(harness.Kind);
            await Assert.That(harness.Abandonment.Outstanding).IsEqualTo(0);
            await Assert.That(harness.ReleaseInputsCalls).IsEqualTo(1);
            await Assert.That(harness.ReleaseAdmissionCalls).IsEqualTo(1);
            await Assert.That(harness.Abi.ReleaseAsyncHandleCalls).IsEqualTo(1);
            await Assert.That(harness.Abi.LiveAsyncHandles).IsEqualTo(0);
            await Assert.That(harness.Abi.DoubleReleases).IsEqualTo(0);
            await Assert.That(harness.Count).IsEqualTo(0);
            await Assert.That(IsCookieHeld(harness.Cookie)).IsFalse();
            harness.Abi.AssertNoCallbackViolations();
        }
        finally
        {
            release.Set();
            if (harness.Abi.PendingTotal > 0)
            {
                harness.Abi.CompletePending(harness.Kind);
            }
        }
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task RepeatedCancelledStartErrorsReleaseBothReferencesAndNeverDisableMsal(CancellationToken ct)
    {
        var abandonment = new BrokerAbandonment();
        for (int attempt = 0; attempt < 4; attempt++)
        {
            var harness = new OperationHarness(StartKind.AcquireTokenSilently) { Abandonment = abandonment };
            StartScript script = harness.Abi.Script(harness.Kind);
            script.Hold = true;
            script.ErrorStatus = 6;
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            script.Entered = entered;
            script.Release = release;
            using var cancellation = new CancellationTokenSource();
            Task<M365BrokerResult<string>> running = Task.Run(() => harness.Run(cancellation.Token), ct);
            await Task.Run(() => entered.Wait(ct), ct);

            await cancellation.CancelAsync();
            await Assert.That(abandonment.Outstanding).IsEqualTo(1);

            try
            {
                release.Set();
                M365BrokerResult<string> result = await running.WaitAsync(ct);
                await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Cancelled);
                // A start error that arrives after the cancellation won never invokes the callback, so
                // both references, the error handle, the native inputs and the admission are released.
                await Assert.That(harness.Abi.ErrorReleaseCalls).IsEqualTo(1);
                await Assert.That(harness.Abi.LiveErrors).IsEqualTo(0);
                await Assert.That(harness.ReleaseInputsCalls).IsEqualTo(1);
                await Assert.That(harness.Abi.ReleaseAsyncHandleCalls).IsEqualTo(1);
                await Assert.That(harness.Abi.LiveAsyncHandles).IsEqualTo(0);
                await Assert.That(harness.ReleaseAdmissionCalls).IsEqualTo(1);
                await Assert.That(harness.ReleaseRawResultCalls).IsEqualTo(0);
                await Assert.That(harness.Abi.CancelCalls).IsEqualTo(0);
                await Assert.That(abandonment.Outstanding).IsEqualTo(0);
                await Assert.That(harness.Count).IsEqualTo(0);
                await Assert.That(IsCookieHeld(harness.Cookie)).IsFalse();
                await Assert.That(harness.Abi.DoubleReleases).IsEqualTo(0);
                harness.Abi.AssertNoCallbackViolations();
            }
            finally
            {
                release.Set();
            }
        }

        await Assert.That(abandonment.Outstanding).IsEqualTo(0);
        await Assert.That(abandonment.Disabled).IsFalse();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task CancellationBeforeTheStartCallNeverInvokesTheNativeExport(CancellationToken ct)
    {
        using var cancellation = new CancellationTokenSource();
        var harness = new OperationHarness(StartKind.DiscoverAccounts)
        {
            BeforeStart = cancellation.Cancel,
        };

        M365BrokerResult<string> result = await harness.Run(cancellation.Token);

        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Cancelled);
        // The export is never entered, so no native handle exists to cancel and nothing stays counted.
        await Assert.That(harness.StartCalls).IsEqualTo(0);
        await Assert.That(harness.Abi.CancelCalls).IsEqualTo(0);
        await Assert.That(harness.Abi.ReleaseAsyncHandleCalls).IsEqualTo(0);
        await Assert.That(harness.ReleaseInputsCalls).IsEqualTo(1);
        await Assert.That(harness.ReleaseAdmissionCalls).IsEqualTo(1);
        await Assert.That(harness.Abandonment.Outstanding).IsEqualTo(0);
        await Assert.That(harness.Count).IsEqualTo(0);
        await Assert.That(harness.CookieAllocated).IsFalse();
        harness.Abi.AssertNoCallbackViolations();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task CancellationBeforeAdmissionNeverSpendsAnAbandonmentSlot(CancellationToken ct)
    {
        var abandonment = new BrokerAbandonment();
        for (int index = 0; index < 3; index++)
        {
            abandonment.Started();
        }

        using var beforeStart = new CancellationTokenSource();
        var harness = new OperationHarness(StartKind.DiscoverAccounts)
        {
            Abandonment = abandonment,
            BeforeStart = beforeStart.Cancel,
        };
        M365BrokerResult<string> result = await harness.Run(beforeStart.Token);

        // Three stuck native starts already hold the cap's slots; a caller that cancels before the
        // export is admitted never enters it, so the fourth slot is never spent and the latch stays open.
        await Assert.That(abandonment.Outstanding).IsEqualTo(3);
        await Assert.That(abandonment.Disabled).IsFalse();
        await Assert.That((result.Failure?.Class, harness.StartCalls, harness.Count, harness.CookieAllocated))
            .IsEqualTo(((M365FailureClass?)M365FailureClass.Cancelled, 0, 0, false));
        harness.Abi.AssertNoCallbackViolations();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task CancelledDiscoveryStartErrorsKeepTheRetainedCookieButNeverDisableMsal(CancellationToken ct)
    {
        var abandonment = new BrokerAbandonment();
        for (int attempt = 0; attempt < 4; attempt++)
        {
            var harness = new OperationHarness(StartKind.DiscoverAccounts)
            {
                Abandonment = abandonment,
                KeepStartErrorCookie = true,
            };
            StartScript script = harness.Abi.Script(harness.Kind);
            script.Hold = true;
            script.ErrorStatus = 6;
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            script.Entered = entered;
            script.Release = release;
            using var cancellation = new CancellationTokenSource();
            Task<M365BrokerResult<string>> running = Task.Run(() => harness.Run(cancellation.Token), ct);
            await Task.Run(() => entered.Wait(ct), ct);

            await cancellation.CancelAsync();
            await Assert.That(abandonment.Outstanding).IsEqualTo(1);

            try
            {
                release.Set();
                M365BrokerResult<string> result = await running.WaitAsync(ct);
                await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Cancelled);
                // The start call returned an error, so nothing is hung: the abandonment slot is released
                // even though the cookie reference stays for a late discovery callback.
                await Assert.That(abandonment.Outstanding).IsEqualTo(0);
                await Assert.That(IsCookieHeld(harness.Cookie)).IsTrue();
                await Assert.That(harness.Count).IsEqualTo(1);
                await Assert.That(harness.Abi.ErrorReleaseCalls).IsEqualTo(1);
                await Assert.That(harness.ReleaseInputsCalls).IsEqualTo(1);
                await Assert.That(harness.Abi.DoubleReleases).IsEqualTo(0);
            }
            finally
            {
                release.Set();
            }
        }

        await Assert.That(abandonment.Outstanding).IsEqualTo(0);
        await Assert.That(abandonment.Disabled).IsFalse();
    }

    private static bool IsCookieHeld(nint cookie)
    {
        if (cookie == 0)
        {
            return false;
        }

        try
        {
            return GCHandle.FromIntPtr(cookie).Target is not null;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    [Test, Timeout(10_000)]
    public async Task ThrowingStartReleasesInputsWithoutPassingAnErrorHandleToNative(CancellationToken ct)
    {
        var harness = new OperationHarness(StartKind.AcquireTokenSilently) { ThrowOnStart = true };
        M365BrokerResult<string> result = await harness.Run(ct);
        await Assert.That((result.Failure?.Class, result.Failure?.Cause, result.Value,
                harness.Abi.GetStatusCalls, harness.Abi.ErrorReleaseAttempts, harness.Abi.ReleaseAsyncHandleCalls,
                harness.ReleaseInputsCalls, harness.Count, harness.Abandonment.Outstanding))
            .IsEqualTo(((M365FailureClass?)M365FailureClass.Backend,
                "MSALRuntime start call failed: EntryPointNotFoundException", (string?)null, 0, 0, 0, 1, 0, 0));
        harness.Abi.AssertNoCallbackViolations();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task ThrowingReadErrorStillDropsBothReferencesAndReleasesAdmission(CancellationToken ct)
    {
        var harness = new OperationHarness(StartKind.AcquireTokenSilently)
        {
            ReadErrorHook = _ => throw new InvalidOperationException("read error failed"),
        };
        harness.Abi.Script(harness.Kind).ErrorStatus = 6;
        await Assert.That(async () => await harness.Run(ct)).Throws<InvalidOperationException>();
        await Assert.That(harness.Count).IsEqualTo(0);
        await Assert.That(harness.ReleaseAdmissionCalls).IsEqualTo(1);
        await Assert.That(harness.ReleaseInputsCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.ReleaseAsyncHandleCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(IsCookieHeld(harness.Cookie)).IsFalse();
        harness.Abi.AssertNoCallbackViolations();
    }

    [Test, RunOn(OS.Windows), Timeout(10_000)]
    public async Task ThrowingReleaseInputsStillReleasesAdmissionAndFreesCookie(CancellationToken ct)
    {
        var harness = new OperationHarness(StartKind.AcquireTokenSilently) { ThrowOnReleaseInputs = true };
        harness.Abi.Script(harness.Kind).ErrorStatus = 6;
        await Assert.That(async () => await harness.Run(ct)).Throws<InvalidOperationException>();
        await Assert.That(harness.Count).IsEqualTo(0);
        await Assert.That(harness.ReleaseAdmissionCalls).IsEqualTo(1);
        await Assert.That(harness.ReleaseInputsCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.ReleaseAsyncHandleCalls).IsEqualTo(1);
        await Assert.That(harness.Abi.DoubleReleases).IsEqualTo(0);
        await Assert.That(IsCookieHeld(harness.Cookie)).IsFalse();
        harness.Abi.AssertNoCallbackViolations();
    }

    private sealed class OperationHarness : OperationHarnessCore<string>
    {
        internal OperationHarness(StartKind kind)
            : base(kind, static _ => M365BrokerResults.Success("ok"))
        {
        }
    }

    private sealed class TrackedBatch : IDisposable
    {
        internal int DisposeCalls { get; private set; }

        public void Dispose() => DisposeCalls++;
    }

    private sealed class BatchOperationHarness(TrackedBatch batch)
        : OperationHarnessCore<TrackedBatch>(
            StartKind.DiscoverAccounts, _ => M365BrokerResults.Success(batch));

    private abstract class OperationHarnessCore<T>
        where T : class
    {
        internal OperationHarnessCore(StartKind kind, Func<nint, M365BrokerResult<T>> readResult)
        {
            Kind = kind;
            ReadResult = readResult;
        }

        internal FakeMsalRuntimeAbi Abi { get; } = new();
        internal ObservingClock Clock { get; } = new();
        internal BrokerAbandonment Abandonment { get; init; } = new();
        internal StartKind Kind { get; }
        internal Func<nint, M365BrokerResult<T>> ReadResult { get; }
        internal bool KeepStartErrorCookie { get; init; }
        internal bool ThrowOnStart { get; init; }
        internal bool ThrowOnReleaseInputs { get; init; }
        internal Func<nint, M365BrokerResult<T>>? ReadErrorHook { get; init; }
        internal Action? BeforeStart { get; init; }
        internal Action? ReleaseAdmissionHook { get; set; }
        internal nint Cookie { get; private set; }
        internal int StartCalls { get; private set; }
        internal int ReleaseInputsCalls { get; private set; }
        internal int ReleaseRawResultCalls { get; private set; }
        internal int ReleaseAdmissionCalls { get; private set; }
        private MsalRuntimeOperation<T>? Operation { get; set; }

        internal bool CookieAllocated =>
            Operation is not null
            && ((GCHandle)typeof(MsalRuntimeOperation<T>)
                .GetField("cookie", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(Operation)!).IsAllocated;

        internal int Count =>
            Operation is null ? -1 : (int)typeof(MsalRuntimeOperation<T>)
                .GetField("count", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(Operation)!;

        internal Task<M365BrokerResult<T>> Run(CancellationToken ct)
        {
            Operation = new MsalRuntimeOperation<T>(
                Abi,
                Abandonment,
                errorHandle =>
                {
                    if (ReadErrorHook is not null)
                    {
                        return ReadErrorHook(errorHandle);
                    }

                    unsafe
                    {
                        int status;
                        _ = Abi.GetStatus(errorHandle, &status);
                    }
                    _ = Abi.ReleaseError(errorHandle);
                    return M365BrokerResults.Fail<T>(M365FailureClass.Backend, "mapped");
                },
                ReadResult,
                resultHandle =>
                {
                    ReleaseRawResultCalls++;
                    _ = Kind == StartKind.DiscoverAccounts
                        ? Abi.ReleaseDiscoverAccountsResult(resultHandle)
                        : Abi.ReleaseAuthResult(resultHandle);
                },
                () =>
                {
                    ReleaseInputsCalls++;
                    if (ThrowOnReleaseInputs)
                    {
                        throw new InvalidOperationException("release inputs failed");
                    }
                },
                KeepStartErrorCookie,
                releaseAdmission: () =>
                {
                    ReleaseAdmissionCalls++;
                    ReleaseAdmissionHook?.Invoke();
                },
                beforeStart: BeforeStart);
            return Operation.RunAsync(
                cookie =>
                {
                    Cookie = cookie;
                    if (ThrowOnStart)
                    {
                        throw new EntryPointNotFoundException();
                    }

                    return Start(Kind, cookie);
                },
                Timeout,
                Clock,
                ct).AsTask();
        }

        private (nint Error, nint AsyncHandle) Start(StartKind kind, nint cookie)
        {
            StartCalls++;
            switch (kind)
            {
                case StartKind.AcquireTokenSilently:
                    {
                        nint error = Abi.AcquireTokenSilentlyAsync(
                            0, "correlation", 0, MsalRuntimeCompletion.CallbackPointer, cookie, out nint asyncHandle);
                        return (error, asyncHandle);
                    }

                case StartKind.SignInSilently:
                    {
                        nint error = Abi.SignInSilentlyAsync(
                            0, "correlation", MsalRuntimeCompletion.CallbackPointer, cookie, out nint asyncHandle);
                        return (error, asyncHandle);
                    }

                case StartKind.DiscoverAccounts:
                    {
                        nint error = Abi.DiscoverAccountsAsync(
                            "client", "correlation", MsalRuntimeCompletion.CallbackPointer, cookie, out nint asyncHandle);
                        return (error, asyncHandle);
                    }

                default:
                    throw new NotSupportedException();
            }
        }
    }

    private sealed class ObservingClock : FakeTimeProvider
    {
        private readonly object gate = new();
        private readonly List<(TimeSpan DueTime, TaskCompletionSource Signal)> waiters = [];
        private readonly List<TimeSpan> created = [];

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = base.CreateTimer(callback, state, dueTime, period);
            lock (gate)
            {
                created.Add(dueTime);
                for (int index = waiters.Count - 1; index >= 0; index--)
                {
                    if (waiters[index].DueTime == dueTime)
                    {
                        waiters[index].Signal.TrySetResult();
                        waiters.RemoveAt(index);
                    }
                }
            }

            return timer;
        }

        internal Task WaitForTimerAsync(TimeSpan dueTime)
        {
            lock (gate)
            {
                if (created.Contains(dueTime))
                {
                    return Task.CompletedTask;
                }

                var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                waiters.Add((dueTime, signal));
                return signal.Task;
            }
        }
    }
}
