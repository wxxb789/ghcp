using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.OpenAiChatProtocol;

/// <summary>The OpenAI error dialect `{error:{message,type,param?,code?,details?}}`.</summary>
public static class OpenAiErrorEncoder
{
    public const string ErrorContentType = "application/json;charset=utf-8";

    public static string LocalErrorType(int status) => ProxyErrorBody.LocalErrorType(status);

    public static byte[] Encode(ProxyError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (error.UpstreamBody is { } body)
        {
            return body;
        }

        return ProxyErrorBody.Encode(error, ProxyErrorBody.TypeFor(error));
    }

    public static async Task WriteAsync(HttpContext context, ProxyError error)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(error);

        ApplyHeaders(context.Response, error);
        byte[] body = Encode(error);
        await context.Response.Body.WriteAsync(body, context.RequestAborted);
    }

    internal static void ApplyHeaders(HttpResponse response, ProxyError error)
    {
        response.StatusCode = error.HttpStatus;
        response.ContentType = ErrorContentType;
        if (error.RetryAfter is { } retryAfter)
        {
            response.Headers["retry-after"] = retryAfter;
        }
    }
}
