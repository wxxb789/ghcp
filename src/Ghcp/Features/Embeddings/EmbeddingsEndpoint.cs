namespace Ghcp.Features.Embeddings;

public static class EmbeddingsEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/embeddings", HandleAsync);
        endpoints.MapPost("/v1/embeddings", HandleAsync);
    }

    private static Task HandleAsync(HttpContext context, EmbeddingsHandler handler) =>
        handler.HandleAsync(context);
}
