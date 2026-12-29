namespace Ghcp.HostTests;

/// <summary>
/// Holds posted continuations instead of running them, so a test can advance a fake clock in the exact
/// window a race would need: after a call produced its result, before its caller resumed to judge it.
/// </summary>
internal sealed class DeferredContinuations : SynchronizationContext
{
    private static readonly TimeSpan PostTimeout = TimeSpan.FromSeconds(5);

    private readonly object sync = new();
    private readonly Queue<(SendOrPostCallback Callback, object? State)> posted = new();

    public override void Post(SendOrPostCallback d, object? state)
    {
        lock (sync)
        {
            posted.Enqueue((d, state));
            Monitor.PulseAll(sync);
        }
    }

    public override void Send(SendOrPostCallback d, object? state) =>
        throw new NotSupportedException("Deferred continuations only support Post.");

    /// <summary>Blocks until a continuation is posted; false when none arrives in the allowed window.</summary>
    internal bool WaitForPost() => WaitForPost(PostTimeout);

    /// <summary>Blocks until a continuation is posted; false when none arrives within <paramref name="timeout"/>.</summary>
    internal bool WaitForPost(TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        lock (sync)
        {
            while (posted.Count == 0)
            {
                TimeSpan remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero || !Monitor.Wait(sync, remaining))
                {
                    return posted.Count > 0;
                }
            }

            return true;
        }
    }

    /// <summary>Runs only the continuations posted so far, so one posted by them stays queued for the next pump.</summary>
    internal void Pump()
    {
        (SendOrPostCallback Callback, object? State)[] batch;
        lock (sync)
        {
            batch = [.. posted];
            posted.Clear();
        }

        SynchronizationContext? previous = Current;
        SetSynchronizationContext(this);
        try
        {
            foreach ((SendOrPostCallback callback, object? state) in batch)
            {
                callback(state);
            }
        }
        finally
        {
            SetSynchronizationContext(previous);
        }
    }

    /// <summary>Runs every continuation currently posted; false when none was queued.</summary>
    internal bool PumpPending()
    {
        lock (sync)
        {
            if (posted.Count == 0)
            {
                return false;
            }
        }

        Pump();
        return true;
    }
}
