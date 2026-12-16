using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

internal sealed class ObservingFakeTimeProvider : FakeTimeProvider
{
    private readonly object _gate = new();
    private readonly List<(long Sequence, TimeSpan DueTime)> _createdTimers = [];
    private readonly List<Waiter> _waiters = [];
    private long _sequence;

    public ObservingFakeTimeProvider(DateTimeOffset start)
        : base(start)
    {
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

    public Task WaitForTimerAsync(TimeSpan dueTime, long afterSequence)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (FindTimerLocked(dueTime, afterSequence))
            {
                return Task.CompletedTask;
            }

            _waiters.Add(new Waiter(dueTime, afterSequence, tcs));
        }

        return tcs.Task;
    }

    public bool HasTimer(TimeSpan dueTime, long afterSequence)
    {
        lock (_gate)
        {
            return FindTimerLocked(dueTime, afterSequence);
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ITimer timer = base.CreateTimer(callback, state, dueTime, period);
        List<TaskCompletionSource>? toSignal = null;
        lock (_gate)
        {
            _sequence++;
            _createdTimers.Add((_sequence, dueTime));
            for (int i = _waiters.Count - 1; i >= 0; i--)
            {
                Waiter waiter = _waiters[i];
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
        foreach ((long sequence, TimeSpan createdDueTime) in _createdTimers)
        {
            if (createdDueTime == dueTime && sequence > afterSequence)
            {
                return true;
            }
        }

        return false;
    }

    private sealed record Waiter(TimeSpan DueTime, long AfterSequence, TaskCompletionSource Signal);
}
