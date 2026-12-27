using Ghcp.Features.DashboardAccessGuard;
using Microsoft.AspNetCore.Http;

namespace Ghcp.Features.DashboardRequests;

public static class DashboardRequestsEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/dashboard/api/requests", HandleAsync)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
    }

    private static async Task HandleAsync(HttpContext context, DashboardRequestsHandler handler)
    {
        try
        {
            RequestsResponse response = handler.Build();
            await DashboardErrorResponses.WriteJsonAsync(
                context,
                response,
                DashboardRequestsJsonContext.Default.RequestsResponse);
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
