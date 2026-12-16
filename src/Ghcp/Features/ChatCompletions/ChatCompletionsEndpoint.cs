namespace Ghcp.Features.ChatCompletions;

public static class ChatCompletionsEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/chat/completions", HandleAsync);
        endpoints.MapPost("/v1/chat/completions", HandleAsync);
    }

    private static Task HandleAsync(HttpContext context, ChatCompletionsHandler handler) =>
        handler.HandleAsync(context);
}
