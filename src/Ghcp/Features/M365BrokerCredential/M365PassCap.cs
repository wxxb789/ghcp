namespace Ghcp.Features.M365BrokerCredential;

/// <summary>
/// The silent pass deadline: one timer and one lock-guarded state shared directly with the active
/// call's <see cref="M365DeadlineGate"/>. When the pass timer expires while a call is in flight, it
/// resolves the active call's gate directly inside the same atomic step as marking the pass expired.
/// The same gate carries the caller/stopping stop signal, so a pass that stopped and a background
/// install launch arbitrate under one lock.
/// </summary>
internal sealed class M365PassCap : IDisposable
{
    private readonly object sync = new();
    private readonly ITimer? timer;
    private readonly CancellationToken callerToken;
    private readonly CancellationToken hostStoppingToken;
    private readonly CancellationTokenRegistration stopRegistration;
    private M365DeadlineGate? activeCall;
    private bool expired;
    private bool stopped;

    /// <summary>
    /// Arms the pass deadline when <paramref name="duration"/> is present, and always marks the pass
    /// stopped when <paramref name="stop"/> cancels, so a pass that stopped never launches an install.
    /// </summary>
    internal M365PassCap(
        TimeProvider time,
        TimeSpan? duration,
        CancellationToken caller,
        CancellationToken hostStopping,
        CancellationToken stop)
    {
        callerToken = caller;
        hostStoppingToken = hostStopping;
        if (duration is { } window)
        {
            timer = time.CreateTimer(
                static state => ((M365PassCap)state!).OnExpired(),
                this,
                window,
                Timeout.InfiniteTimeSpan);
        }

        // Registered under the same gate as the expiry check: a cancellation that arrives while the
        // launch holds the gate stops the pass before the next launch can observe it as active.
        stopRegistration = stop.Register(
            static state => ((M365PassCap)state!).OnStopped(), this, useSynchronizationContext: false);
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

    /// <summary>True as soon as the raw caller token, raw host stopping token, or pass stop gate has cancelled.</summary>
    internal bool IsStopRequested
    {
        get
        {
            if (callerToken.IsCancellationRequested || hostStoppingToken.IsCancellationRequested)
            {
                return true;
            }

            lock (sync)
            {
                return stopped;
            }
        }
    }

    /// <summary>
    /// Runs <paramref name="start"/> inside the pass gate only while the pass has neither expired nor
    /// stopped, so an expiring cap, a caller cancellation and a background install launch arbitrate
    /// atomically.
    /// </summary>
    internal bool TryRunWhileActive(Action start)
    {
        lock (sync)
        {
            if (expired || stopped
                || callerToken.IsCancellationRequested
                || hostStoppingToken.IsCancellationRequested)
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

    private void OnStopped()
    {
        lock (sync)
        {
            stopped = true;
        }
    }

    public void Dispose()
    {
        timer?.Dispose();
        stopRegistration.Dispose();
    }
}
