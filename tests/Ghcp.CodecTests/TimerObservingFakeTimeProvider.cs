using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

/// <summary>A fake clock that records every created timer, so a test can prove a wait was registered before
/// it advances time, and can advance only once the timer it expects exists.</summary>
public sealed class TimerObservingFakeTimeProvider : FakeTimeProvider
{
    private readonly object _gate = new();
    private readonly List<(long Sequence, TimeSpan DueTime)> _created = [];
    private readonly List<TimerWaiter> _waiters = [];
    private int _timerCount;
    private long _sequence;

    public int CreatedTimerCount
    {
        get
        {
            lock (_gate)
            {
                return _timerCount;
            }
        }
    }

    public long TimerSequence
    {
        get
        {
            lock (_gate)
            {
                return _sequence;
            }
        }
    }

    /// <summary>Completes when a timer with <paramref name="dueTime"/> has been created after
    /// <paramref name="afterSequence"/> (0 matches any).</summary>
    public Task WaitForTimerAsync(TimeSpan dueTime, long afterSequence = 0)
    {
        lock (_gate)
        {
            if (FindTimerLocked(dueTime, afterSequence))
            {
                return Task.CompletedTask;
            }

            var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add(new TimerWaiter(dueTime, afterSequence, waiter));
            return waiter.Task;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ITimer timer = base.CreateTimer(callback, state, dueTime, period);
        List<TaskCompletionSource>? toSignal = null;
        lock (_gate)
        {
            _timerCount++;
            _sequence++;
            _created.Add((_sequence, dueTime));
            for (int i = _waiters.Count - 1; i >= 0; i--)
            {
                TimerWaiter waiter = _waiters[i];
                if (waiter.DueTime == dueTime && waiter.AfterSequence < _sequence)
                {
                    toSignal ??= [];
                    toSignal.Add(waiter.Signal);
                    _waiters.RemoveAt(i);
                }
            }
        }

        if (toSignal is not null)
        {
            foreach (TaskCompletionSource signal in toSignal)
            {
                signal.TrySetResult();
            }
        }

        return timer;
    }

    private bool FindTimerLocked(TimeSpan dueTime, long afterSequence)
    {
        foreach ((long sequence, TimeSpan createdDueTime) in _created)
        {
            if (createdDueTime == dueTime && sequence > afterSequence)
            {
                return true;
            }
        }

        return false;
    }

    private sealed record TimerWaiter(TimeSpan DueTime, long AfterSequence, TaskCompletionSource Signal);
}
