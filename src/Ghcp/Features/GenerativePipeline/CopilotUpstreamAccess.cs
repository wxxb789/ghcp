using Ghcp.Features.UpstreamDispatch;

namespace Ghcp.Features.GenerativePipeline;

public sealed record CopilotUpstreamAccess(UpstreamDispatcher Dispatcher, CopilotUpstream Upstream)
{
    public override string ToString() => $"CopilotUpstreamAccess({Upstream})";
}
