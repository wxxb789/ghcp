namespace Ghcp.Features.UpstreamDispatch;

public sealed class CopilotUpstreamState
{
    private CopilotUpstream? _upstream;

    public CopilotUpstream Upstream =>
        Volatile.Read(ref _upstream)
        ?? throw new InvalidOperationException("the Copilot upstream is not initialized");

    public void Initialize(CopilotUpstream upstream)
    {
        ArgumentNullException.ThrowIfNull(upstream);

        if (Interlocked.CompareExchange(ref _upstream, upstream, null) is not null)
        {
            throw new InvalidOperationException("the Copilot upstream is already initialized");
        }
    }
}
