using System.Text.Json.Serialization.Metadata;
using Ghcp.Kernel.DashboardWire;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Ghcp.Features.DashboardAccessGuard;

/// <summary>Dashboard JSON/error response helpers with base headers and exact Kernel error bodies.</summary>
public static partial class DashboardErrorResponses
{
    public static Task WriteForbiddenAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        DashboardBaseHeaders.Apply(context.Response);
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "application/json";
        return context.Response.Body.WriteAsync(DashboardApiErrorBody.Forbidden, context.RequestAborted).AsTask();
    }

    public static Task WriteErrorAsync(HttpContext context, int status, string message)
    {
        ArgumentNullException.ThrowIfNull(context);
        DashboardBaseHeaders.Apply(context.Response);
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        return context.Response.Body.WriteAsync(
            DashboardApiErrorBody.Error(message),
            context.RequestAborted).AsTask();
    }

    public static Task WriteJsonAsync<T>(HttpContext context, T value, JsonTypeInfo<T> typeInfo, int status = 200)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(typeInfo);
        DashboardBaseHeaders.Apply(context.Response);
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        byte[] body = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);
        return context.Response.Body.WriteAsync(body, context.RequestAborted).AsTask();
    }

    public static void LogRequestFailure(ILoggerFactory loggerFactory, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ArgumentNullException.ThrowIfNull(exception);
        LogRequestFailed(loggerFactory.CreateLogger("Dashboard"), exception.GetType().Name);
    }

    [LoggerMessage(EventId = 1601, Level = LogLevel.Warning, Message = "Dashboard request failed ({ExceptionType}).")]
    private static partial void LogRequestFailed(ILogger logger, string exceptionType);
}
