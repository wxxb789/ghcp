using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Ghcp.Features.LoopbackCors;

/// <summary>Reference CORS policy middleware for public API routes; protected paths fall through.</summary>
public sealed class LoopbackCorsMiddleware
{
    public Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        string pathname = context.Request.Path.Value ?? string.Empty;
        if (string.IsNullOrEmpty(pathname) || pathname[0] != '/' || LoopbackCorsPolicy.IsProtectedPath(pathname))
        {
            return next(context);
        }

        string? allowed = LoopbackCorsPolicy.AllowedOrigin(
            context.Request.Headers.TryGetValue("origin", out StringValues originValues)
                ? originValues.ToString()
                : null);
        if (HttpMethods.IsOptions(context.Request.Method))
        {
            context.Response.StatusCode = StatusCodes.Status204NoContent;
            context.Response.Headers.Vary = LoopbackCorsPolicy.PreflightVary;
            if (allowed is not null)
            {
                context.Response.Headers["Access-Control-Allow-Origin"] = allowed;
            }

            context.Response.Headers["Access-Control-Allow-Methods"] = HeaderOrFallback(
                context.Request.Headers,
                "access-control-request-method",
                LoopbackCorsPolicy.FallbackAllowMethods);
            context.Response.Headers["Access-Control-Allow-Headers"] = HeaderOrFallback(
                context.Request.Headers,
                "access-control-request-headers",
                LoopbackCorsPolicy.FallbackAllowHeaders);
            context.Response.Headers["Access-Control-Max-Age"] = LoopbackCorsPolicy.PreflightMaxAge;
            return Task.CompletedTask;
        }

        context.Response.Headers.Vary = "Origin";
        if (allowed is not null)
        {
            context.Response.Headers["Access-Control-Allow-Origin"] = allowed;
        }

        return next(context);
    }

    private static StringValues HeaderOrFallback(IHeaderDictionary headers, string name, string fallback) =>
        headers.TryGetValue(name, out StringValues values) ? values : fallback;
}
