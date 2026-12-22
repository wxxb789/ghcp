namespace Ghcp.Features.UpstreamDispatch;

public sealed class UpstreamTimeoutPolicy : IDisposable
{
    private static readonly TimeSpan MaximumTimerDelay = TimeSpan.FromMilliseconds(uint.MaxValue - 1L);

    private readonly CancellationTokenSource? _deadline;
    private readonly CancellationTokenRegistration _callerRegistration;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _duration;
    private readonly long _startedAt;
    private ITimer? _longTimer;

    internal UpstreamTimeoutPolicy(TimeProvider clock, TimeSpan duration, CancellationToken caller)
    {
        _clock = clock;
        _duration = duration;
        if (duration == TimeSpan.Zero || caller.IsCancellationRequested)
        {
            Token = caller;
            return;
        }

        _deadline = duration <= MaximumTimerDelay ? new CancellationTokenSource(duration, clock) : new CancellationTokenSource();
        if (caller.CanBeCanceled)
        {
            _callerRegistration = caller.UnsafeRegister(
                static state =>
                {
                    try
                    {
                        ((CancellationTokenSource)state!).Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                        // The caller token fired while Dispose was tearing the source down; the
                        // deadline this policy represented is already over.
                    }
                }, _deadline);
        }

        Token = _deadline.Token;
        if (duration > MaximumTimerDelay)
        {
            // CLI seconds can exceed the BCL's per-timer limit. Keep the requested deadline
            // and re-arm only for these long durations; do not make a valid value time out early.
            _startedAt = clock.GetTimestamp();
            _longTimer = clock.CreateTimer(static state => ((UpstreamTimeoutPolicy)state!).Tick(), this,
                MaximumTimerDelay, Timeout.InfiniteTimeSpan);
        }
    }

    public CancellationToken Token { get; }

    public void Dispose()
    {
        if (_duration > MaximumTimerDelay && _deadline is not null)
        {
            lock (_deadline)
            {
                _longTimer?.Dispose();
                _longTimer = null;
            }
        }

        _callerRegistration.Dispose();
        _deadline?.Dispose();
    }

    private void Tick()
    {
        lock (_deadline!)
        {
            if (_longTimer is null)
            {
                return;
            }

            TimeSpan remaining = _duration - _clock.GetElapsedTime(_startedAt);
            if (remaining <= TimeSpan.Zero)
            {
                _deadline!.Cancel();
            }
            else
            {
                TimeSpan next = remaining < MaximumTimerDelay ? remaining : MaximumTimerDelay;
                _longTimer.Change(TimeSpan.FromMilliseconds(Math.Ceiling(next.TotalMilliseconds)), Timeout.InfiniteTimeSpan);
            }
        }
    }
}
