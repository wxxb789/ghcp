namespace Ghcp.Features.ResponsesResources;

public static class ResponsesResourcesEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/responses/input_tokens", HandleInputTokensAsync);
        endpoints.MapPost("/v1/responses/input_tokens", HandleInputTokensAsync);
        endpoints.MapGet("/responses/{responseId}/input_items", HandleInputItemsAsync);
        endpoints.MapGet("/v1/responses/{responseId}/input_items", HandleInputItemsAsync);
        endpoints.MapGet("/responses/{responseId}", HandleRetrieveAsync);
        endpoints.MapGet("/v1/responses/{responseId}", HandleRetrieveAsync);
        endpoints.MapDelete("/responses/{responseId}", HandleDeleteAsync);
        endpoints.MapDelete("/v1/responses/{responseId}", HandleDeleteAsync);
    }

    private static Task HandleInputTokensAsync(HttpContext context, ResponsesResourcesHandler handler) =>
        handler.HandleInputTokensAsync(context);

    private static Task HandleInputItemsAsync(HttpContext context, ResponsesResourcesHandler handler) =>
        handler.HandleInputItemsAsync(context);

    private static Task HandleRetrieveAsync(HttpContext context, ResponsesResourcesHandler handler) =>
        handler.HandleRetrieveAsync(context);

    private static Task HandleDeleteAsync(HttpContext context, ResponsesResourcesHandler handler) =>
        handler.HandleDeleteAsync(context);
}
