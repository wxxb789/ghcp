namespace Ghcp.Features.Responses;

public static class ResponsesEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/responses", HandleAsync);
        endpoints.MapPost("/v1/responses", HandleAsync);
    }

    private static Task HandleAsync(HttpContext context, ResponsesHandler handler) =>
        handler.HandleAsync(context);
}
