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
        var tcs = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (FindTimerSequenceLocked(dueTime, afterSequence) is not null)
            {
                return Task.CompletedTask;
            }

            _waiters.Add(new Waiter(dueTime, afterSequence, tcs));
        }

        return tcs.Task;
    }

    public Task<long> WaitForNextTimerAsync(TimeSpan dueTime, long afterSequence)
    {
        var tcs = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (FindTimerSequenceLocked(dueTime, afterSequence) is { } sequence)
            {
                return Task.FromResult(sequence);
            }

            _waiters.Add(new Waiter(dueTime, afterSequence, tcs));
        }

        return tcs.Task;
    }

    public bool HasTimer(TimeSpan dueTime, long afterSequence)
    {
        lock (_gate)
        {
            return FindTimerSequenceLocked(dueTime, afterSequence) is not null;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ITimer timer = base.CreateTimer(callback, state, dueTime, period);
        List<TaskCompletionSource<long>>? toSignal = null;
        long sequence;
        lock (_gate)
        {
            _sequence++;
            _createdTimers.Add((_sequence, dueTime));
            sequence = _sequence;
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
            foreach (TaskCompletionSource<long> signal in toSignal)
            {
                signal.TrySetResult(sequence);
            }
        }

        return timer;
    }

    private long? FindTimerSequenceLocked(TimeSpan dueTime, long afterSequence)
    {
        foreach ((long sequence, TimeSpan createdDueTime) in _createdTimers)
        {
            if (createdDueTime == dueTime && sequence > afterSequence)
            {
                return sequence;
            }
        }

        return null;
    }

    private sealed record Waiter(TimeSpan DueTime, long AfterSequence, TaskCompletionSource<long> Signal);
}
