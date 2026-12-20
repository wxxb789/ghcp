using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

// Use FakeTimeProvider for UTC and monotonic time, controlling the order in
// which equal-deadline timers fire so the pump reaches quiescence between them.
internal sealed class ScheduleClock(DateTimeOffset start, DeterministicTaskScheduler scheduler) : FakeTimeProvider(start)
{
    private readonly HashSet<ScheduleTimer> _timers = [];
    private readonly DateTimeOffset _start = start;
    private long _sequence;
    private DeterministicTaskScheduler Scheduler { get; } = scheduler;

    public long Milliseconds => (long)(GetUtcNow() - _start).TotalMilliseconds;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Scheduler.AssertPumpThread();
        var timer = new ScheduleTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    public void AdvanceToQuiescence(int ms)
    {
        long end = Milliseconds + ms;
        while (true)
        {
            ScheduleTimer? next = null;
            foreach (ScheduleTimer timer in _timers)
            {
                if (timer.Due <= end && (next is null || (timer.Due, timer.Sequence).CompareTo((next.Due, next.Sequence)) < 0))
                {
                    next = timer;
                }
            }
            if (next is null)
            {
                break;
            }

            Advance(TimeSpan.FromMilliseconds(next.Due - Milliseconds));
            next.Fire();
            Scheduler.Pump();
        }
        Advance(TimeSpan.FromMilliseconds(end - Milliseconds));
    }

    private sealed class ScheduleTimer(ScheduleClock owner, TimerCallback callback, object? state) : ITimer
    {
        private TimeSpan _period;
        private bool _disposed;
        public long Due { get; private set; }
        public long Sequence { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            owner.Scheduler.AssertPumpThread();
            if (_disposed)
            {
                return false;
            }
            _period = period;
            if (dueTime == Timeout.InfiniteTimeSpan)
            {
                owner._timers.Remove(this);
            }
            else
            {
                Due = owner.Milliseconds + (long)Math.Ceiling(dueTime.TotalMilliseconds);
                Sequence = ++owner._sequence;
                owner._timers.Add(this);
            }
            return true;
        }

        public void Fire()
        {
            owner.Scheduler.AssertPumpThread();
            Change(_period > TimeSpan.Zero ? _period : Timeout.InfiniteTimeSpan, _period);
            callback(state);
        }

        public void Dispose()
        {
            owner.Scheduler.AssertPumpThread();
            _disposed = true;
            owner._timers.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
