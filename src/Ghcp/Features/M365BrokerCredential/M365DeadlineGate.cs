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
    private const int Admitted = 4;

    private int order;
    private Task? cancelTask;

    /// <summary>
    /// Atomically admits the backend call into execution before invoking the operation. Returns false
    /// if a deadline or caller cancellation has already won; once admitted, a later deadline/cancel
    /// can still win arbitration while the operation is running.
    /// </summary>
    internal bool TryAdmitBackend() => Interlocked.CompareExchange(ref order, Admitted, Waiting) == Waiting;

    /// <summary>
    /// Records the deadline win atomically, wakes the caller immediately, and dispatches backend
    /// cancellation on the thread pool so a slow or blocking native cancel never delays timeout return.
    /// </summary>
    internal void TriggerTimeout()
    {
        if (!TryTransitionToTerminal(TimerFirst))
        {
            // The backend already returned: its exact result stands and it is not cancelled.
            return;
        }

        wakeTimeout?.Invoke();
        SignalBackendCancel();
    }

    /// <summary>
    /// Records caller cancellation atomically, wakes the caller immediately, and dispatches backend
    /// cancellation asynchronously so caller cancellation can never block inside a native cancel.
    /// </summary>
    internal void TriggerCallerCancel()
    {
        if (!TryTransitionToTerminal(CallerCancelled))
        {
            return;
        }

        wakeCancelled?.Invoke();
        SignalBackendCancel();
    }

    private bool TryTransitionToTerminal(int target)
    {
        while (true)
        {
            int current = Volatile.Read(ref order);
            if (current is not (Waiting or Admitted))
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref order, target, current) == current)
            {
                return true;
            }
        }
    }

    /// <summary>
    /// Publishes <c>IsCancellationRequested == true</c> synchronously on <see cref="backendCancellation"/>
    /// via <see cref="CancellationTokenSource.CancelAsync"/> while running registered callbacks on the
    /// thread pool, so a cold probe or backend sees cancellation immediately without blocking the caller.
    /// </summary>
    private void SignalBackendCancel()
    {
        try
        {
            Task pendingCancel = backendCancellation.CancelAsync();
            Volatile.Write(ref cancelTask, pendingCancel);
        }
        catch (ObjectDisposedException)
        {
            // The call already finished and disposed its token; no backend work remains.
        }
    }

    /// <summary>Awaits any in-flight <see cref="CancellationTokenSource.CancelAsync"/> callbacks before disposing the CTS.</summary>
    internal async Task WaitForCancelAsync()
    {
        if (Volatile.Read(ref cancelTask) is { } pendingCancel)
        {
            try
            {
                await pendingCancel;
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>Called when the backend's call returned, before its result is judged.</summary>
    internal bool TryCompleteBackend() => TryTransitionToTerminal(BackendFirst);

    /// <summary>True only when a deadline won before the backend returned.</summary>
    internal bool TimedOut => Volatile.Read(ref order) == TimerFirst;

    /// <summary>True only when the backend returned before any deadline won.</summary>
    internal bool BackendWon => Volatile.Read(ref order) == BackendFirst;

    /// <summary>True once any terminal state (timeout, caller cancel, or backend completion) has won.</summary>
    internal bool Settled => Volatile.Read(ref order) is TimerFirst or BackendFirst or CallerCancelled;
}
