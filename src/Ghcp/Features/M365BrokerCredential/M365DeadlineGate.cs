namespace Ghcp.Features.M365BrokerCredential;

/// <summary>
/// Arbitrates which side of one bounded broker call cancelled first: the deadline or the call itself.
/// The timer must record its win <em>before</em> it cancels the backend's token, and the backend's
/// completion must record its win at the moment the call returns, so a backend that reports its own
/// cancellation is never guessed into a deadline failure and a deadline that won keeps winning.
/// </summary>
internal sealed class M365DeadlineGate(CancellationTokenSource attempt)
{
    private const int Waiting = 0;
    private const int TimerFirst = 1;
    private const int BackendFirst = 2;

    private int order;

    /// <summary>
    /// Called from the per-call timer's own callback: records the deadline first and only then cancels
    /// the backend's token, so a backend observing that cancellation maps to the deadline.
    /// </summary>
    internal void TriggerTimeout()
    {
        if (Interlocked.CompareExchange(ref order, TimerFirst, Waiting) != Waiting)
        {
            // The backend already returned: its exact result stands and it is not cancelled.
            return;
        }

        try
        {
            attempt.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The call already finished and disposed its token; the deadline simply has no backend left.
        }
    }

    /// <summary>Called when the backend's call returned, before its result is judged.</summary>
    internal void TryCompleteBackend() => Interlocked.CompareExchange(ref order, BackendFirst, Waiting);

    /// <summary>True only when the timer won before the backend returned.</summary>
    internal bool TimedOut => Volatile.Read(ref order) == TimerFirst;

    /// <summary>True only when the backend returned before the timer won.</summary>
    internal bool BackendWon => Volatile.Read(ref order) == BackendFirst;

    internal bool TimerWon => TimedOut;
}
