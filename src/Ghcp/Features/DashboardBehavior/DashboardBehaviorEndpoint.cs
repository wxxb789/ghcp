using Ghcp.Features.DashboardAccessGuard;
using Microsoft.AspNetCore.Http;

namespace Ghcp.Features.DashboardBehavior;

public static class DashboardBehaviorEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/dashboard/api/behavior", HandleAsync)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
    }

    private static async Task HandleAsync(HttpContext context, DashboardBehaviorHandler handler)
    {
        try
        {
            BehaviorResponse response = handler.Build();
            await DashboardErrorResponses.WriteJsonAsync(
                context,
                response,
                DashboardBehaviorJsonContext.Default.BehaviorResponse);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
        }
        catch
        {
            if (!context.Response.HasStarted)
            {
                await DashboardErrorResponses.WriteErrorAsync(context, 500, "Dashboard request failed.");
            }
        }
    }
}
