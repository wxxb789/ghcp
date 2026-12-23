namespace Ghcp.Features.M365BrokerCredential;

/// <summary>
/// Arbitrates which side of one bounded broker call won first: a deadline (per-call or pass cap),
/// caller cancellation, or the backend call itself. Cancellation visibility is published synchronously
/// via <see cref="CancellationTokenSource.CancelAsync"/> before waking the caller, while callbacks run
/// off-thread so a blocking native cancel can never stall timeout or caller-cancellation return.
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
    private readonly object cancelSync = new();
    private Task? cancelTask;
    private bool cancelPublished;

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

        // Publish IsCancellationRequested == true BEFORE waking the caller so any backend/cold-probe
        // step observing the token after the caller wakes is guaranteed to see cancellation, while
        // CancelAsync still runs callbacks off-thread so the timer/caller never stalls.
        SignalBackendCancel();
        wakeTimeout?.Invoke();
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

        SignalBackendCancel();
        wakeCancelled?.Invoke();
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
        lock (cancelSync)
        {
            if (cancelPublished)
            {
                return;
            }

            cancelPublished = true;
            try
            {
                cancelTask = backendCancellation.CancelAsync();
            }
            catch (ObjectDisposedException)
            {
                // The call already finished and disposed its token; no backend work remains.
            }
        }
    }

    /// <summary>Awaits any in-flight <see cref="CancellationTokenSource.CancelAsync"/> callbacks before disposing the CTS.</summary>
    internal async Task WaitForCancelAsync()
    {
        Task? pendingCancel;
        lock (cancelSync)
        {
            // If a deadline or caller cancel won the gate and has not reached SignalBackendCancel yet,
            // complete the cancel publication under cancelSync before disposing the CTS so callbacks
            // never race with Dispose().
            if (!cancelPublished && Volatile.Read(ref order) is TimerFirst or CallerCancelled)
            {
                cancelPublished = true;
                try
                {
                    cancelTask = backendCancellation.CancelAsync();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            pendingCancel = cancelTask;
        }

        if (pendingCancel is not null)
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
