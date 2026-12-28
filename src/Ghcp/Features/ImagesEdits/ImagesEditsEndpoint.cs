using Ghcp.Features.ImagesGenerations;

namespace Ghcp.Features.ImagesEdits;

public static class ImagesEditsEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/images/edits", HandleAsync);
        endpoints.MapPost("/v1/images/edits", HandleAsync);
    }

    private static Task HandleAsync(HttpContext context, ImagesHandler handler) =>
        handler.HandleEditsAsync(context, ImagesMultipartCodec.ParseAsync);
}
