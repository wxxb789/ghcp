using Ghcp.Features.AccountRegistry;
using Ghcp.Features.DashboardAccessGuard;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Ghcp.Features.DashboardRefresh;

public static class DashboardRefreshEndpoint
{
    public const string GenericFailureMessage = "Account management request failed.";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/dashboard/api/refresh", HandleAsync)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
    }

    private static async Task HandleAsync(
        HttpContext context,
        DashboardRefreshHandler handler,
        ILoggerFactory loggerFactory)
    {
        try
        {
            MetadataRefreshResponse response = await handler.RefreshAsync(new DashboardRefreshRequest());
            await DashboardErrorResponses.WriteJsonAsync(
                context,
                response,
                DashboardRefreshJsonContext.Default.MetadataRefreshResponse);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
        }
        catch (AccountManagementException exception)
        {
            if (!context.Response.HasStarted)
            {
                await DashboardErrorResponses.WriteErrorAsync(context, exception.Status, exception.Message);
            }
        }
        catch (Exception exception)
        {
            DashboardErrorResponses.LogRequestFailure(loggerFactory, exception);
            if (!context.Response.HasStarted)
            {
                await DashboardErrorResponses.WriteErrorAsync(context, 500, GenericFailureMessage);
            }
        }
    }
}
