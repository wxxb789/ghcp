using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

/// <summary>A fake clock that counts created timers, so a test can prove the deadline was registered
/// before it advances time.</summary>
public sealed class TimerObservingFakeTimeProvider : FakeTimeProvider
{
    private int _timerCount;

    public int CreatedTimerCount => Volatile.Read(ref _timerCount);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Interlocked.Increment(ref _timerCount);
        return base.CreateTimer(callback, state, dueTime, period);
    }
}
