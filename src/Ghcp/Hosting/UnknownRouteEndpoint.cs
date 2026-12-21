using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Kernel.ErrorDialect;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Hosting;

/// <summary>The terminal unmatched-route / wrong-method 404 in the request path's error dialect.</summary>
public static class UnknownRouteEndpoint
{
    public const string NotFoundMessage = "Unknown endpoint. Check the request path.";

    public static void Map(WebApplication app)
    {
        app.MapFallback(HandleAsync);
    }

    public static Task HandleAsync(HttpContext context) => WriteNotFoundAsync(context);

    public static async Task WriteNotFoundAsync(HttpContext context, string? dialectPath = null)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        var error = new ProxyError(ProxyErrorKind.NotFound, 404, NotFoundMessage);
        string? path = dialectPath ?? context.Request.Path.Value;
        byte[] body;
        if (ErrorDialect.ForPath(path) == ErrorDialectKind.Anthropic)
        {
            body = AnthropicErrorEncoder.Encode(error);
        }
        else
        {
            body = OpenAiErrorEncoder.Encode(error);
        }

        context.Response.StatusCode = 404;
        context.Response.ContentType = "application/json;charset=utf-8";
        await context.Response.Body.WriteAsync(body, context.RequestAborted);
    }
}
