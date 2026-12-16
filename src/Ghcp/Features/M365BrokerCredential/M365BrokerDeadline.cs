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
            pending = operation(linked.Token).AsTask();
            M365BrokerResult<T> result = await pending.WaitAsync(linked.Token);
            linked.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            if (pending is not null)
            {
                _ = ObserveAsync(pending);
            }

            return timer.IsCancellationRequested && !cancellationToken.IsCancellationRequested
                ? M365BrokerResults.Fail<T>(M365FailureClass.Timeout, "broker call deadline exceeded")
                : M365BrokerResults.Fail<T>(M365FailureClass.Cancelled, "broker call cancelled");
        }
    }

    private static async Task ObserveAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception)
        {
            // The request has already returned. Do not surface a late broker exception.
        }
    }
}
