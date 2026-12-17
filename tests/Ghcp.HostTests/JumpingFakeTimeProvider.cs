using Microsoft.Extensions.Time.Testing;

namespace Ghcp.HostTests;

/// <summary>
/// A fake clock that can jump forward inside `CreateTimer`: the schedule loop reads the deadline,
/// then a clock jump lands before the timer is registered, so the timer is due a whole delay late.
/// </summary>
internal sealed class JumpingFakeTimeProvider : FakeTimeProvider
{
    private TimeSpan? _dueTimeToMatch;
    private TimeSpan? _jumpAmount;

    public JumpingFakeTimeProvider(DateTimeOffset start)
        : base(start)
    {
    }

    public void JumpWhenCreatingTimerOf(TimeSpan dueTime, TimeSpan amount)
    {
        _dueTimeToMatch = dueTime;
        _jumpAmount = amount;
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (_dueTimeToMatch == dueTime && _jumpAmount is { } amount)
        {
            _dueTimeToMatch = null;
            _jumpAmount = null;
            Advance(amount);
        }

        return base.CreateTimer(callback, state, dueTime, period);
    }
}
