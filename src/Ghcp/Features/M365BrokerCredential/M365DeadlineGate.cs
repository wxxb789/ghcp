namespace Ghcp.Features.M365BrokerCredential;

/// <summary>
/// Arbitrates which side of one bounded broker call won first: a deadline (per-call or pass cap),
/// caller cancellation, or the backend call itself. Publishing the caller's wake signal happens
/// strictly before notifying the backend asynchronously on the thread pool, so a blocking native
/// cancel callback can never stall timeout OR caller-cancellation return (nor block any caller lock).
/// </summary>
internal sealed class M365DeadlineGate(
    CancellationTokenSource backendCancellation,
    Action? wakeTimeout = null,
    Action? wakeCancelled = null)
{
    private const int Waiting = 0;
    private const int TimerFirst = 1;
    private const int BackendFirst = 2;
    private const int CallerCancelled = 3;

    private int order;

    /// <summary>
    /// Records the deadline win atomically, wakes the caller immediately, and dispatches backend
    /// cancellation on the thread pool so a slow or blocking native cancel never delays timeout return.
    /// </summary>
    internal void TriggerTimeout()
    {
        if (Interlocked.CompareExchange(ref order, TimerFirst, Waiting) != Waiting)
        {
            // The backend already returned: its exact result stands and it is not cancelled.
            return;
        }

        wakeTimeout?.Invoke();
        QueueBackendCancel();
    }

    /// <summary>
    /// Records caller cancellation atomically, wakes the caller immediately, and dispatches backend
    /// cancellation asynchronously so caller cancellation can never block inside a native cancel.
    /// </summary>
    internal void TriggerCallerCancel()
    {
        if (Interlocked.CompareExchange(ref order, CallerCancelled, Waiting) != Waiting)
        {
            return;
        }

        wakeCancelled?.Invoke();
        QueueBackendCancel();
    }

    private void QueueBackendCancel() =>
        ThreadPool.UnsafeQueueUserWorkItem(
            static state =>
            {
                try
                {
                    state.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // The call already finished and disposed its token; no backend work remains.
                }
            },
            backendCancellation,
            preferLocal: false);

    /// <summary>Called when the backend's call returned, before its result is judged.</summary>
    internal bool TryCompleteBackend() => Interlocked.CompareExchange(ref order, BackendFirst, Waiting) == Waiting;

    /// <summary>True only when a deadline won before the backend returned.</summary>
    internal bool TimedOut => Volatile.Read(ref order) == TimerFirst;

    /// <summary>True only when the backend returned before any deadline won.</summary>
    internal bool BackendWon => Volatile.Read(ref order) == BackendFirst;

    /// <summary>True once any terminal state (timeout, caller cancel, or backend completion) has won.</summary>
    internal bool Settled => Volatile.Read(ref order) != Waiting;
}
