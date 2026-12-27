using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Ghcp.Features.RequestCorrelation;

/// <summary>
/// Reads the raw x-request-id header unchanged, binds the per-request correlation record and
/// writes the correlation id in OnStarting so it wins before headers flush.
/// </summary>
public sealed class RequestCorrelationMiddleware(RequestCorrelationAccessor accessor) : IMiddleware
{
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        string? rawHeader = context.Request.Headers.TryGetValue(
            RequestCorrelation.HeaderName,
            out StringValues headerValues)
            ? headerValues.ToString()
            : null;

        RequestCorrelation correlation = RequestCorrelation.Create(rawHeader);
        using IDisposable scope = accessor.Bind(correlation);
        context.Response.OnStarting(WriteResponseHeader, (context, correlation));
        await next(context);
    }

    private static Task WriteResponseHeader(object state)
    {
        var (context, correlation) = ((HttpContext Context, RequestCorrelation Correlation))state;
        context.Response.Headers[RequestCorrelation.HeaderName] = correlation.ResponseRequestId;
        return Task.CompletedTask;
    }
}
