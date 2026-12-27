using Ghcp.Features.DashboardAccessGuard;
using Microsoft.AspNetCore.Http;

namespace Ghcp.Features.DashboardModels;

public static class DashboardModelsEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/dashboard/api/models", HandleAsync)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
    }

    private static async Task HandleAsync(HttpContext context, DashboardModelsHandler handler)
    {
        try
        {
            string? target = context.Request.Query["target"].ToString();
            (DashboardModelCatalog? catalog, string? unknownTarget) = handler.Build(target);
            if (catalog is null)
            {
                await DashboardErrorResponses.WriteErrorAsync(
                    context,
                    404,
                    $"Unknown target \"{unknownTarget}\".");
                return;
            }

            DashboardModelsResponse response = handler.ToResponse(catalog);
            await DashboardErrorResponses.WriteJsonAsync(
                context,
                response,
                DashboardModelsJsonContext.Default.DashboardModelsResponse);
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
