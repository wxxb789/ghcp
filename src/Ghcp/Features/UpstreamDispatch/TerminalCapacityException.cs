using Ghcp.Features.UpstreamRecovery;

namespace Ghcp.Features.UpstreamDispatch;

public sealed class TerminalCapacityException : Exception
{
    private int _fallbackClaimed;

    internal TerminalCapacityException(Exception source, UpstreamRecoveryRecord recovery)
        : base(source.Message, source)
    {
        Recovery = recovery;
    }

    public bool IsTerminalCapacity529 => true;

    public UpstreamRecoveryRecord Recovery { get; }

    public bool TryClaimFallback() => Interlocked.Exchange(ref _fallbackClaimed, 1) == 0;
}
