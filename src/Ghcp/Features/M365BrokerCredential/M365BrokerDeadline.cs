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
            () => callerWake.TrySetResult(
                M365BrokerResults.Fail<T>(M365FailureClass.Timeout, "broker call deadline exceeded")));
        using var timer = new CancellationTokenSource(duration, time);
        using CancellationTokenRegistration fired = timer.Token.Register(gate.TriggerTimeout);
        using CancellationTokenRegistration callerCancelled = cancellationToken.Register(
            static state => ((TaskCompletionSource<M365BrokerResult<T>>)state!).TrySetResult(
                M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "broker call cancelled")),
            callerWake,
            useSynchronizationContext: false);
        pass?.Attach(gate);
        var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, backendCancellation.Token);
        Task<M365BrokerResult<T>>? pending = null;
        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "broker call cancelled");
            }

            if (gate.TimedOut)
            {
                return M365BrokerResults.Fail<T>(M365FailureClass.Timeout, "broker call deadline exceeded");
            }

            pending = Task.Run(
                async () =>
                {
                    M365BrokerResult<T> result = await operation(linked.Token);
                    if (gate.TryCompleteBackend())
                    {
                        callerWake.TrySetResult(result);
                    }
                    return result;
                },
                CancellationToken.None);
            _ = ObserveAndDisposeAsync(pending, linked, backendCancellation, callerWake, gate, cancellationToken);
            M365BrokerResult<T> result = await callerWake.Task;
            return Settle(result, gate, cancellationToken);
        }
        finally
        {
            pass?.Detach(gate);
            if (pending is null)
            {
                linked.Dispose();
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
        M365BrokerResult<T> result, M365DeadlineGate gate, CancellationToken cancellationToken)
        where T : class =>
        cancellationToken.IsCancellationRequested
            ? M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "broker call cancelled")
            : gate.TimedOut
                ? M365BrokerResults.Fail<T>(M365FailureClass.Timeout, "broker call deadline exceeded")
                : result;

    private static async Task ObserveAndDisposeAsync<T>(
        Task<M365BrokerResult<T>> task,
        CancellationTokenSource linked,
        CancellationTokenSource backendCancellation,
        TaskCompletionSource<M365BrokerResult<T>> callerWake,
        M365DeadlineGate gate,
        CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
            callerWake.TrySetResult(
                gate.TimedOut && !cancellationToken.IsCancellationRequested
                    ? M365BrokerResults.Fail<T>(M365FailureClass.Timeout, "broker call deadline exceeded")
                    : M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "broker call cancelled"));
        }
        catch (Exception ex)
        {
            callerWake.TrySetException(ex);
        }
        finally
        {
            linked.Dispose();
            backendCancellation.Dispose();
        }
    }
}
