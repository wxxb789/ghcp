using System.Text.Encodings.Web;
using System.Text.Json;
using Ghcp.Features.DashboardAccessGuard;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Ghcp.Features.DashboardModels;

public static class DashboardModelsEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/dashboard/api/models", HandleAsync)
            .AddEndpointFilter<DashboardAccessGuardFilter>();
    }

    private static async Task HandleAsync(
        HttpContext context,
        DashboardModelsHandler handler,
        ILoggerFactory loggerFactory)
    {
        try
        {
            string? target = context.Request.Query["target"].FirstOrDefault();
            (DashboardModelCatalog? catalog, string? unknownTarget) = handler.Build(target);
            if (catalog is null)
            {
                string quotedTarget = JsonEncodedText.Encode(
                    unknownTarget ?? string.Empty,
                    JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString();
                await DashboardErrorResponses.WriteErrorAsync(
                    context,
                    404,
                    $"Unknown target \"{quotedTarget}\".");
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
