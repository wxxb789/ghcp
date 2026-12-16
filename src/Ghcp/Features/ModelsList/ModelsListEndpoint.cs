namespace Ghcp.Features.ModelsList;

public static class ModelsListEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/models", HandleAsync);
        endpoints.MapGet("/v1/models", HandleAsync);
    }

    private static Task HandleAsync(HttpContext context, ModelsListHandler handler) => handler.HandleAsync(context);
}
