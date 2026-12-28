namespace Ghcp.Features.Decisions;

public static class DecisionsEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/decisions", HandleAsync);
        endpoints.MapPost("/v1/decisions", HandleAsync);
    }

    private static Task HandleAsync(HttpContext context, DecisionsHandler handler) =>
        handler.HandleAsync(context);
}
