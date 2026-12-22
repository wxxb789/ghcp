using Ghcp.Platform;

namespace Ghcp.Features.M365BrokerCredential;

internal static class M365BrokerDeadline
{
    internal static async ValueTask<M365BrokerResult<T>> RunAsync<T>(
        Func<CancellationToken, ValueTask<M365BrokerResult<T>>> operation, TimeSpan duration,
        TimeProvider time, CancellationToken cancellationToken) where T : class
    {
        using var timer = new CancellationTokenSource(duration, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timer.Token, cancellationToken);
        Task<M365BrokerResult<T>>? pending = null;
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            pending = Task.Run(() => operation(linked.Token).AsTask(), CancellationToken.None);
            M365BrokerResult<T> result = await pending.WaitAsync(linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            return Settle(result, timer, cancellationToken);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            // The backend may have committed its result in the same instant the deadline fired. The
            // committed result is the single arbiter and wins over a synthesized deadline failure; a
            // still-pending call is never waited on, so the deadline stays strictly bounded.
            if (pending is { IsCompletedSuccessfully: true } completed)
            {
                return Settle(completed.Result, timer, cancellationToken);
            }

            if (pending is not null)
            {
                _ = ObserveAsync(pending);
            }

            return timer.IsCancellationRequested && !cancellationToken.IsCancellationRequested
                ? M365BrokerResults.Fail<T>(M365FailureClass.Timeout, "broker call deadline exceeded")
                : M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "broker call cancelled");
        }
    }

    /// <summary>
    /// A committed backend result stands, except for a cancellation the backend reports only because the
    /// per-call timer cancelled its own token: that is a deadline failure, so the chain keeps falling back
    /// instead of treating it as the caller abandoning the request.
    /// </summary>
    private static M365BrokerResult<T> Settle<T>(
        M365BrokerResult<T> result, CancellationTokenSource timer, CancellationToken cancellationToken)
        where T : class =>
        result.Failure?.Class == M365FailureClass.Cancelled
        && timer.IsCancellationRequested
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
