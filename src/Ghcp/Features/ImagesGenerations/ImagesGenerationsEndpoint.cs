namespace Ghcp.Features.ImagesGenerations;

public static class ImagesGenerationsEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/images/generations", HandleAsync);
        endpoints.MapPost("/v1/images/generations", HandleAsync);
    }

    private static Task HandleAsync(HttpContext context, ImagesHandler handler) =>
        handler.HandleGenerationsAsync(context);
}
