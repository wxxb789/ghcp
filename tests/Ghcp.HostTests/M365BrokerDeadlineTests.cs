using Ghcp.Features.M365BrokerCredential;
using Ghcp.Platform;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

public sealed class M365BrokerDeadlineTests
{
    [Test, Timeout(10_000)]
    public async Task CommittedCancellationWithoutTheDeadlineStaysCancelled(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        M365BrokerResult<object> result = await M365BrokerDeadline.RunAsync(
            _ => ValueTask.FromResult(
                M365BrokerResults.Fail<object>(M365FailureClass.Cancelled, "backend cancelled itself")),
            TimeSpan.FromSeconds(30),
            time,
            ct);

        // Only the per-call timer may turn a backend's own cancellation into a deadline failure.
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Cancelled);

        // The gate recorded the backend first; a deadline that would have fired later cannot rewrite it.
        time.Advance(TimeSpan.FromSeconds(30));
        await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Cancelled);
    }

    [Test, Timeout(10_000)]
    public async Task TimerThatWinsRelabelsTheBackendCancellationItCaused(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        ValueTask<M365BrokerResult<object>> call = M365BrokerDeadline.RunAsync(
            token =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(5), ct);
                return ValueTask.FromResult(
                    M365BrokerResults.Fail<object>(M365FailureClass.Cancelled, "backend saw its token cancelled"));
            },
            TimeSpan.FromSeconds(30),
            time,
            ct);
        try
        {
            await Task.Run(() => entered.Wait(TimeSpan.FromSeconds(5)), ct);
            // The deadline records its win before it cancels the backend's token, so the cancellation
            // the backend reports afterwards is a deadline failure even though it is reported in-band.
            time.Advance(TimeSpan.FromSeconds(30));
            M365BrokerResult<object> result = await call.AsTask().WaitAsync(ct);
            await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
        }
        finally
        {
            release.Set();
        }
    }

    [Test, Timeout(10_000)]
    public async Task GateKeepsTheSideThatArrivedFirst(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using (var backendFirst = new CancellationTokenSource())
        {
            var gate = new M365DeadlineGate(backendFirst);
            gate.TryCompleteBackend();
            gate.TriggerTimeout();

            await Assert.That(gate.BackendWon).IsTrue();
            await Assert.That(gate.TimedOut).IsFalse();
            // A backend that already returned is never cancelled by a deadline that lost the race.
            await Assert.That(backendFirst.IsCancellationRequested).IsFalse();
        }

        using (var timerFirst = new CancellationTokenSource())
        {
            using var cancelled = new ManualResetEventSlim();
            using CancellationTokenRegistration reg = timerFirst.Token.Register(cancelled.Set);
            var gate = new M365DeadlineGate(timerFirst);
            gate.TriggerTimeout();
            gate.TryCompleteBackend();

            await Assert.That(gate.TimedOut).IsTrue();
            await Assert.That(gate.BackendWon).IsFalse();
            await Task.Run(() => cancelled.Wait(TimeSpan.FromSeconds(5), ct), ct);
            await Assert.That(timerFirst.IsCancellationRequested).IsTrue();
        }
    }

    [Test, Timeout(10_000)]
    public async Task BlockingBackendCancelCallbackNeverStallsTimeoutReturn(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        using var entered = new ManualResetEventSlim();
        using var cancelEntered = new ManualResetEventSlim();
        using var cancelExited = new ManualResetEventSlim();
        using var releaseCancel = new ManualResetEventSlim();
        using var releaseOp = new ManualResetEventSlim();
        using var opExited = new ManualResetEventSlim();
        ValueTask<M365BrokerResult<object>> call = M365BrokerDeadline.RunAsync(
            token =>
            {
                // Register a blocking cancellation callback (simulating a stalled native CancelAsyncOperation).
                using CancellationTokenRegistration block = token.Register(() =>
                {
                    cancelEntered.Set();
                    try
                    {
                        releaseCancel.Wait(TimeSpan.FromSeconds(5));
                    }
                    finally
                    {
                        cancelExited.Set();
                    }
                });
                entered.Set();
                try
                {
                    releaseOp.Wait(TimeSpan.FromSeconds(5), ct);
                    return ValueTask.FromResult(M365BrokerResults.Success(new object()));
                }
                finally
                {
                    opExited.Set();
                }
            },
            TimeSpan.FromSeconds(30),
            time,
            ct);
        try
        {
            await Task.Run(() => entered.Wait(TimeSpan.FromSeconds(5)), ct);
            // Advance under Task.Run so a synchronous blocking cancel would stall Advance itself.
            await Task.Run(() => time.Advance(TimeSpan.FromSeconds(30)), ct).WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, ct);
            M365BrokerResult<object> result = await call.AsTask().WaitAsync(TimeSpan.FromSeconds(2), TimeProvider.System, ct);
            await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
            // Verify the backend cancel callback was dispatched and is STILL blocked when Timeout returned!
            bool enteredCancel = await Task.Run(() => cancelEntered.Wait(TimeSpan.FromSeconds(2), ct), ct);
            await Assert.That(enteredCancel).IsTrue();
            await Assert.That(cancelExited.IsSet).IsFalse();
            await Assert.That(releaseCancel.IsSet).IsFalse();
        }
        finally
        {
            releaseCancel.Set();
            releaseOp.Set();
            // Both threads must be done before the events they wait on are disposed by the using scopes.
            bool cancelled = cancelExited.Wait(TimeSpan.FromSeconds(2), CancellationToken.None);
            bool operated = opExited.Wait(TimeSpan.FromSeconds(2), CancellationToken.None);
            await Assert.That(cancelled).IsTrue();
            await Assert.That(operated).IsTrue();
        }
    }

    [Test, Timeout(10_000)]
    public async Task SynchronousOperationIsBoundedByDeadline(CancellationToken ct)
    {
        var time = new FakeTimeProvider();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        ValueTask<M365BrokerResult<object>> call = M365BrokerDeadline.RunAsync(
            token =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(5), ct);
                token.ThrowIfCancellationRequested();
                return ValueTask.FromResult(M365BrokerResults.Success(new object()));
            },
            TimeSpan.FromSeconds(30),
            time,
            ct);
        try
        {
            await Task.Run(() => entered.Wait(TimeSpan.FromSeconds(5)), ct);
            time.Advance(TimeSpan.FromSeconds(30));
            M365BrokerResult<object> result = await call.AsTask().WaitAsync(ct);
            await Assert.That(result.Failure?.Class).IsEqualTo(M365FailureClass.Timeout);
        }
        finally
        {
            release.Set();
        }
    }
}
