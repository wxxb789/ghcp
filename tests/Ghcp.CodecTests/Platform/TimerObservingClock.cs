using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests.Platform;

internal sealed class TimerObservingClock : FakeTimeProvider
{
    private readonly object gate = new();
    private readonly List<(long Sequence, TimeSpan DueTime)> created = [];
    private readonly List<(TimeSpan DueTime, long AfterSequence, TaskCompletionSource Signal)> waiters = [];
    private long sequence;

    internal long TimerSequence
    {
        get
        {
            lock (gate)
            {
                return sequence;
            }
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ITimer timer = base.CreateTimer(callback, state, dueTime, period);
        lock (gate)
        {
            long current = ++sequence;
            created.Add((current, dueTime));
            for (int index = waiters.Count - 1; index >= 0; index--)
            {
                if (waiters[index].DueTime == dueTime && waiters[index].AfterSequence < current)
                {
                    waiters[index].Signal.TrySetResult();
                    waiters.RemoveAt(index);
                }
            }
        }

        return timer;
    }

    internal Task WaitForTimerAsync(TimeSpan dueTime, long afterSequence)
    {
        lock (gate)
        {
            if (created.Any(item => item.DueTime == dueTime && item.Sequence > afterSequence))
            {
                return Task.CompletedTask;
            }

            var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            waiters.Add((dueTime, afterSequence, signal));
            return signal.Task;
        }
    }
}
