using Ghcp.Features.LoopbackPeerGuard;

namespace Ghcp.Features.UsageStatus;

public static class UsageStatusEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/usage", static (HttpContext context, UsageStatusHandler handler) => handler.HandleAsync(context))
            .AddEndpointFilter<LoopbackPeerGuardFilter>();
    }
}
