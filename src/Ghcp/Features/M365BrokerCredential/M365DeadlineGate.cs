namespace Ghcp.Features.M365BrokerCredential;

/// <summary>
/// Arbitrates which side of one bounded broker call won first: a deadline (per-call or pass cap)
/// or the backend call itself. Publishing the caller's wake signal happens strictly before
/// notifying the backend asynchronously, so a blocking native cancel callback can never stall the
/// caller past the deadline.
/// </summary>
internal sealed class M365DeadlineGate(
    CancellationTokenSource backendCancellation,
    Action? wakeCaller = null)
{
    private const int Waiting = 0;
    private const int TimerFirst = 1;
    private const int BackendFirst = 2;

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

        wakeCaller?.Invoke();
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
    }

    /// <summary>Called when the backend's call returned, before its result is judged.</summary>
    internal bool TryCompleteBackend() => Interlocked.CompareExchange(ref order, BackendFirst, Waiting) == Waiting;

    /// <summary>True only when a deadline won before the backend returned.</summary>
    internal bool TimedOut => Volatile.Read(ref order) == TimerFirst;

    /// <summary>True only when the backend returned before any deadline won.</summary>
    internal bool BackendWon => Volatile.Read(ref order) == BackendFirst;
}
