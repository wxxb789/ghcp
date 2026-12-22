using Ghcp.Platform;

namespace Ghcp.Features.M365BrokerCredential;

internal static class M365BrokerDeadline
{
    /// <summary>
    /// Runs one bounded broker call. <paramref name="pass"/> is the silent pass cap that judges it: it
    /// is completed in the same instant a cancellation the backend itself reported is produced.
    /// </summary>
    internal static async ValueTask<M365BrokerResult<T>> RunAsync<T>(
        Func<CancellationToken, ValueTask<M365BrokerResult<T>>> operation, TimeSpan duration,
        TimeProvider time, CancellationToken cancellationToken, M365PassCap? pass = null) where T : class
    {
        using var attempt = new CancellationTokenSource();
        using var timer = new CancellationTokenSource(duration, time);
        var gate = new M365DeadlineGate(attempt);
        // The timer's own callback records the win before the backend's token is cancelled; the
        // registration order against the linked source therefore never decides anything.
        using CancellationTokenRegistration fired = timer.Token.Register(gate.TriggerTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, attempt.Token);
        Task<M365BrokerResult<T>>? pending = null;
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            pending = Task.Run(
                async () =>
                {
                    M365BrokerResult<T> result = await operation(linked.Token);
                    // Recorded inside the call itself, before the task completes: a genuine backend
                    // result, including a backend cancellation, is never misclassified, and the pass cap
                    // cannot claim a cancellation that was already produced when it fires.
                    gate.TryCompleteBackend();
                    if (gate.BackendWon && result.Failure?.Class == M365FailureClass.Cancelled)
                    {
                        pass?.TryCompleteBackend();
                    }

                    return result;
                },
                CancellationToken.None);
            M365BrokerResult<T> result = await pending.WaitAsync(linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            return Settle(result, gate, cancellationToken);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            // The backend may have returned in the same instant the deadline fired. The gate decided
            // which side won atomically; a backend that won completes its task immediately after
            // recording that, and a still-pending call is never waited on, so the deadline stays bounded.
            if (pending is not null && gate.BackendWon)
            {
                return Settle(await pending, gate, cancellationToken);
            }

            if (pending is not null)
            {
                _ = ObserveAsync(pending);
            }

            return gate.TimedOut && !cancellationToken.IsCancellationRequested
                ? M365BrokerResults.Fail<T>(M365FailureClass.Timeout, "broker call deadline exceeded")
                : M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "broker call cancelled");
        }
    }

    /// <summary>
    /// A committed backend result stands, except for a cancellation the backend reports because the
    /// per-call timer cancelled its own token <em>before</em> the call returned: that is a deadline
    /// failure, so the chain keeps falling back instead of treating it as the caller abandoning the
    /// request. A result the backend produced before the timer fired is never relabelled.
    /// </summary>
    private static M365BrokerResult<T> Settle<T>(
        M365BrokerResult<T> result, M365DeadlineGate gate, CancellationToken cancellationToken)
        where T : class =>
        result.Failure?.Class == M365FailureClass.Cancelled
        && gate.TimedOut
        && !cancellationToken.IsCancellationRequested
            ? M365BrokerResults.Fail<T>(M365FailureClass.Timeout, "broker call deadline exceeded")
            : result;

    private static async Task ObserveAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception)
        {
        }
    }
}
