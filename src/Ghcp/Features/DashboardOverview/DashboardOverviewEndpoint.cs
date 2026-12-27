using Ghcp.Features.DashboardAccessGuard;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Ghcp.Features.DashboardOverview;

public static class DashboardOverviewEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/dashboard/api/overview", HandleAsync)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
    }

    private static async Task HandleAsync(
        HttpContext context,
        DashboardOverviewHandler handler,
        ILoggerFactory loggerFactory)
    {
        try
        {
            DashboardOverviewResponse response = await handler.BuildAsync(context.RequestAborted);
            await DashboardErrorResponses.WriteJsonAsync(
                context,
                response,
                DashboardOverviewJsonContext.Default.DashboardOverviewResponse);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            DashboardErrorResponses.LogRequestFailure(loggerFactory, exception);
            if (!context.Response.HasStarted)
            {
                await DashboardErrorResponses.WriteErrorAsync(context, 500, "Dashboard request failed.");
            }
        }
    }
}
