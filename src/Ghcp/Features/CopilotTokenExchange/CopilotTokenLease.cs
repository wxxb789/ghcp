using Ghcp.Kernel.UpstreamCredentials;

namespace Ghcp.Features.CopilotTokenExchange;

public sealed record CopilotTokenLease(
    UpstreamBearer Bearer,
    int RefreshInSeconds)
{
    public override string ToString() =>
        $"CopilotTokenLease({Bearer.ApiBase}, refreshIn={RefreshInSeconds}s)";
}
