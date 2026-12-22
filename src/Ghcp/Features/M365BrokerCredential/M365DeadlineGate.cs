namespace Ghcp.Features.M365BrokerCredential;

/// <summary>
/// Records which side of one bounded broker call cancelled first. The deadline only relabels a failure
/// as a timeout when the timer fired <em>before</em> the backend produced its result, so a backend that
/// reports its own cancellation is never guessed into a deadline failure.
/// </summary>
internal sealed class M365DeadlineGate
{
    private const int Waiting = 0;
    private const int TimerFirst = 1;
    private const int BackendFirst = 2;

    private int order;

    /// <summary>Called from the per-call timer's own callback.</summary>
    internal void TimerFired() => Interlocked.CompareExchange(ref order, TimerFirst, Waiting);

    /// <summary>Called when the backend's call completed, before its result is judged.</summary>
    internal void BackendReturned() => Interlocked.CompareExchange(ref order, BackendFirst, Waiting);

    /// <summary>True only when the timer fired before the backend returned; a race resolves conservatively.</summary>
    internal bool TimerWon => Volatile.Read(ref order) == TimerFirst;
}
