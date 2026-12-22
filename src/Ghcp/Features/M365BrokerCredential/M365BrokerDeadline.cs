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
        var gate = new M365DeadlineGate(attempt);
        using var timer = new CancellationTokenSource(duration, time);
        // Register both the per-call timer AND the pass cap (when present) into the SAME single gate
        // so one atomic CompareExchange settles backend completion vs per-call timer vs pass cap!
        using CancellationTokenRegistration fired = timer.Token.Register(gate.TriggerTimeout);
        using CancellationTokenRegistration passFired = pass is not null
            ? pass.Token.Register(gate.TriggerTimeout)
            : default;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, attempt.Token);
        Task<M365BrokerResult<T>>? pending = null;
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            if (pass?.TimedOut == true)
            {
                gate.TriggerTimeout();
                linked.Token.ThrowIfCancellationRequested();
            }

            pending = Task.Run(
                async () =>
                {
                    M365BrokerResult<T> result = await operation(linked.Token);
                    // One atomic CompareExchange arbitrates this call against BOTH the per-call timer
                    // and the pass cap: if the backend returns first, its exact result (including a
                    // genuine backend Cancelled) stands and is never rewritten by a later pass cap;
                    // if either timer won first, Settle returns Timeout (never a late success).
                    gate.TryCompleteBackend();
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
        gate.TimedOut && !cancellationToken.IsCancellationRequested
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
