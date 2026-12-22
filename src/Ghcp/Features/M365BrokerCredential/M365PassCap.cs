namespace Ghcp.Features.M365BrokerCredential;

/// <summary>
/// The silent pass deadline: one timer, one gate and one token. The timer records its win before the
/// pass token is cancelled, so a backend that reports its own cancellation is only relabelled when the
/// cap really fired before that call returned.
/// </summary>
internal sealed class M365PassCap : IDisposable
{
    private readonly CancellationTokenSource cancellation = new();
    private readonly M365DeadlineGate gate;
    private readonly ITimer timer;

    internal M365PassCap(TimeProvider time, TimeSpan duration)
    {
        gate = new M365DeadlineGate(cancellation);
        timer = time.CreateTimer(
            static state => ((M365DeadlineGate)state!).TriggerTimeout(),
            gate,
            duration,
            Timeout.InfiniteTimeSpan);
    }

    internal CancellationToken Token => cancellation.Token;

    /// <summary>True only when the cap fired before the call it is judging returned.</summary>
    internal bool TimedOut => gate.TimedOut;

    /// <summary>
    /// Records the instant a call produced its own cancellation, so a cap that fires while the caller's
    /// continuation is still pending can no longer claim that call as the deadline it caused.
    /// </summary>
    internal void TryCompleteBackend() => gate.TryCompleteBackend();

    public void Dispose()
    {
        timer.Dispose();
        cancellation.Dispose();
    }
}
