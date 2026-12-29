using Ghcp.Platform;

namespace Ghcp.Features.M365BrokerCredential;

internal static class M365BrokerDeadline
{
    /// <summary>
    /// Runs one bounded broker call. Both the per-call timer and an optional <paramref name="pass"/>
    /// cap arbitrate directly against the same single <see cref="M365DeadlineGate"/>, and caller
    /// wake-up is decoupled from backend cancellation so a slow native cancel never stalls return.
    /// </summary>
    internal static async ValueTask<M365BrokerResult<T>> RunAsync<T>(
        Func<CancellationToken, ValueTask<M365BrokerResult<T>>> operation, TimeSpan duration,
        TimeProvider time, CancellationToken cancellationToken, M365PassCap? pass = null) where T : class
    {
        var backendCancellation = new CancellationTokenSource();
        var callerWake = new TaskCompletionSource<M365BrokerResult<T>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new M365DeadlineGate(
            backendCancellation,
            wakeTimeout: () => callerWake.TrySetResult(
                M365BrokerResults.Fail<T>(M365FailureClass.Timeout, "broker call deadline exceeded")),
            wakeCancelled: () => callerWake.TrySetResult(
                M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "broker call cancelled")));
        using var timer = new CancellationTokenSource(duration, time);
        using CancellationTokenRegistration fired = timer.Token.Register(gate.TriggerTimeout);
        // Caller cancellation routes through the SAME single gate (waking callerWake synchronously and
        // cancelling backendCancellation asynchronously on the thread pool) — never linking caller
        // directly to backend so a blocking native cancel cannot stall caller cancellation or caller locks!
        using CancellationTokenRegistration callerCancelled = cancellationToken.Register(
            static state => ((M365DeadlineGate)state!).TriggerCallerCancel(),
            gate,
            useSynchronizationContext: false);
        pass?.Attach(gate);
        Task<M365BrokerResult<T>>? pending = null;
        try
        {
            if (cancellationToken.IsCancellationRequested || pass?.IsStopRequested == true)
            {
                gate.TriggerCallerCancel();
                return M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "broker call cancelled");
            }

            if (gate.TimedOut)
            {
                return M365BrokerResults.Fail<T>(M365FailureClass.Timeout, "broker call deadline exceeded");
            }

            pending = Task.Run(
                async () =>
                {
                    // Atomically claim start permission through the same gate before invoking operation:
                    // if a timeout or caller cancellation already won, operation is NEVER called!
                    if (cancellationToken.IsCancellationRequested
                        || pass?.IsStopRequested == true)
                    {
                        // Settle the gate and wake callerWake synchronously so callerWake never waits
                        // for a delayed linked-token callback or loses to a per-call timeout.
                        gate.TriggerCallerCancel();
                        return M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "broker call cancelled");
                    }

                    if (!gate.TryAdmitBackend())
                    {
                        return M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "broker call cancelled");
                    }

                    try
                    {
                        M365BrokerResult<T> result = await operation(backendCancellation.Token);
                        if (gate.TryCompleteBackend())
                        {
                            callerWake.TrySetResult(result);
                        }

                        return result;
                    }
                    catch (OperationCanceledException)
                    {
                        if (gate.TryCompleteBackend())
                        {
                            callerWake.TrySetResult(
                                M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "broker call cancelled"));
                        }

                        return M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "broker call cancelled");
                    }
                    catch (Exception ex)
                    {
                        if (gate.TryCompleteBackend())
                        {
                            callerWake.TrySetException(ex);
                        }

                        throw;
                    }
                },
                CancellationToken.None);
            _ = ObserveAndDisposeAsync(pending, gate, backendCancellation);
            M365BrokerResult<T> result = await callerWake.Task;
            return Settle(result, gate, pass, cancellationToken);
        }
        finally
        {
            pass?.Detach(gate);
            if (pending is null)
            {
                // Ensure any concurrent timer/caller cancel that won the gate has finished publishing
                // CancelAsync() before backendCancellation is disposed.
                await gate.WaitForCancelAsync();
                backendCancellation.Dispose();
            }
        }
    }

    /// <summary>
    /// A committed backend result stands only when the backend won the gate before any deadline; once
    /// a deadline wins, caller return is unconditionally <see cref="M365FailureClass.Timeout"/>
    /// unless the caller itself cancelled.
    /// </summary>
    private static M365BrokerResult<T> Settle<T>(
        M365BrokerResult<T> result, M365DeadlineGate gate, M365PassCap? pass, CancellationToken cancellationToken)
        where T : class =>
        cancellationToken.IsCancellationRequested || pass?.IsStopRequested == true
            ? M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "broker call cancelled")
            : gate.TimedOut
                ? M365BrokerResults.Fail<T>(M365FailureClass.Timeout, "broker call deadline exceeded")
                : result;

    private static async Task ObserveAndDisposeAsync(
        Task task, M365DeadlineGate gate, CancellationTokenSource backendCancellation)
    {
        try
        {
            // Fire-and-forget cleanup must never post to an ambient SynchronizationContext: a host
            // context would otherwise interleave this continuation with the caller wake-up and make
            // the backend/deadline arbitration order unobservable.
            await task.ConfigureAwait(false);
        }
        catch (Exception)
        {
        }
        finally
        {
            await gate.WaitForCancelAsync().ConfigureAwait(false);
            backendCancellation.Dispose();
        }
    }
}
