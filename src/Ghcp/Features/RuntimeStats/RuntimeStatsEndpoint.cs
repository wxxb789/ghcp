using Ghcp.Features.LoopbackPeerGuard;

namespace Ghcp.Features.RuntimeStats;

public static class RuntimeStatsEndpoint
{
    public const string Path = "/_ghcp/runtime-stats";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Path, static (HttpContext context, RuntimeStatsHandler handler) => handler.HandleAsync(context))
            .AddEndpointFilter<LoopbackPeerGuardFilter>();
    }
}
