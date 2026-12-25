namespace Ghcp.Features.MessagesCountTokens;

public static class MessagesCountTokensEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        // ASP.NET route matching already tolerates the trailing slash; the contract pins
        // `/v1/messages/count_tokens/` as passing without a second route string.
        endpoints.MapPost("/v1/messages/count_tokens", HandleAsync);
    }

    private static Task HandleAsync(HttpContext context, MessagesCountTokensHandler handler) =>
        handler.HandleAsync(context);
}
