using Ghcp.Features.LoopbackPeerGuard;

namespace Ghcp.Features.TokenStatus;

public static class TokenStatusEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/token", static (HttpContext context, TokenStatusHandler handler) => handler.HandleAsync(context))
            .AddEndpointFilter<LoopbackPeerGuardFilter>();
    }
}
