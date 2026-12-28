namespace Ghcp.Features.SystemOne;

public static class SystemOneEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/systemone", HandleAsync);
        endpoints.MapPost("/v1/systemone", HandleAsync);
    }

    private static Task HandleAsync(HttpContext context, SystemOneHandler handler) =>
        handler.HandleAsync(context);
}
