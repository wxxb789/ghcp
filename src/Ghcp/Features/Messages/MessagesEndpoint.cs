namespace Ghcp.Features.Messages;

public static class MessagesEndpoint
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/v1/messages", HandleAsync);
    }

    private static Task HandleAsync(HttpContext context, MessagesHandler handler) =>
        handler.HandleAsync(context);
}
