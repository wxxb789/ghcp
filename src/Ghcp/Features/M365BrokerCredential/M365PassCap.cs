namespace Ghcp.Features.M365BrokerCredential;

/// <summary>
/// The silent pass deadline: one timer and one lock-guarded state shared directly with the active
/// call's <see cref="M365DeadlineGate"/>. When the pass timer expires while a call is in flight, it
/// resolves the active call's gate directly inside the same atomic step as marking the pass expired.
/// </summary>
internal sealed class M365PassCap : IDisposable
{
    private readonly object sync = new();
    private readonly ITimer timer;
    private M365DeadlineGate? activeCall;
    private bool expired;

    internal M365PassCap(TimeProvider time, TimeSpan duration)
    {
        timer = time.CreateTimer(
            static state => ((M365PassCap)state!).OnExpired(),
            this,
            duration,
            Timeout.InfiniteTimeSpan);
    }

    /// <summary>True once the pass deadline has expired.</summary>
    internal bool TimedOut
    {
        get
        {
            lock (sync)
            {
                return expired;
            }
        }
    }

    /// <summary>
    /// Runs <paramref name="start"/> inside the pass cap's expiry gate only while the cap has not
    /// expired, so an expiring cap and a background install launch arbitrate atomically.
    /// </summary>
    internal bool TryRunWhileActive(Action start)
    {
        lock (sync)
        {
            if (expired)
            {
                return false;
            }

            start();
            return true;
        }
    }

    /// <summary>
    /// Attaches one in-flight call's gate directly to the pass cap. If the pass already expired,
    /// triggers the gate immediately so the call is never admitted after expiry.
    /// </summary>
    internal void Attach(M365DeadlineGate gate)
    {
        bool alreadyExpired;
        lock (sync)
        {
            alreadyExpired = expired;
            if (!alreadyExpired)
            {
                activeCall = gate;
            }
        }

        if (alreadyExpired)
        {
            gate.TriggerTimeout();
        }
    }

    /// <summary>Detaches a call's gate once the call settles.</summary>
    internal void Detach(M365DeadlineGate gate)
    {
        lock (sync)
        {
            if (ReferenceEquals(activeCall, gate))
            {
                activeCall = null;
            }
        }
    }

    private void OnExpired()
    {
        lock (sync)
        {
            if (expired)
            {
                return;
            }

            // Settle the active call's gate BEFORE publishing expired = true: the gate's single atomic
            // CompareExchange is the commit point, so once expired becomes visible, no in-flight backend
            // can still claim BackendFirst.
            activeCall?.TriggerTimeout();
            activeCall = null;
            expired = true;
        }
    }

    public void Dispose()
    {
        timer.Dispose();
    }
}
