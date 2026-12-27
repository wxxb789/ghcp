using Ghcp.Features.AccountRouting;
using Ghcp.Features.RequestActivity;
using Ghcp.Features.RequestConsoleLog;
using Ghcp.Features.RequestCorrelation;

namespace Ghcp.Hosting;

/// <summary>
/// Hosting request observation lifecycle: start non-OPTIONS/non-dashboard requests, bind the
/// request recorder, mark stream ownership at headers and complete/log the terminal record.
/// </summary>
public static class RequestActivityMiddleware
{
    public static async Task InvokeAsync(
        HttpContext context,
        RequestDelegate next,
        RequestActivityStore store,
        RequestActivityAccessor activityAccessor,
        RequestCorrelationAccessor correlationAccessor,
        RequestConsoleLogWriter consoleLog,
        AccountRuntimeTable runtimeTable,
        AccountRuntimeAccessor runtimeAccessor)
    {
        string url = BuildUrl(context);
        string? endpoint = RequestEndpointClassifier.Classify(url);
        if (HttpMethods.IsOptions(context.Request.Method) || endpoint is null)
        {
            await next(context);
            return;
        }

        RequestCorrelation correlation = correlationAccessor.Current
            ?? throw new InvalidOperationException("Request correlation was not bound.");
        string? accountName = runtimeTable.RoutingEnabled ? runtimeAccessor.Current.Name : null;
        store.Start(correlation.RequestId, accountName, context.Request.Method, endpoint);
        using IDisposable activityScope = activityAccessor.Bind(
            store,
            correlation.RequestId,
            correlation.CallerRequestId,
            accountName);
        RequestActivityRecorder recorder = activityAccessor.Current
            ?? throw new InvalidOperationException("Request activity accessor was not bound.");
        using CancellationTokenRegistration abortRegistration = context.RequestAborted.Register(
            static state => ((RequestActivityRecorder)state!).MarkAborted(),
            recorder);
        if (context.RequestAborted.IsCancellationRequested)
        {
            recorder.MarkAborted();
        }

        context.Response.OnStarting(CompleteStreamAtHeaders, (store, correlation.RequestId, context));
        Exception? failure = null;
        try
        {
            await next(context);
        }
        catch (Exception ex)
        {
            failure = ex;
            throw;
        }
        finally
        {
            int status = failure is null ? context.Response.StatusCode : StatusCodes.Status500InternalServerError;
            if (failure is not null && !context.RequestAborted.IsCancellationRequested)
            {
                store.RecordErrorIfMissing(
                    correlation.RequestId,
                    RequestErrorSanitizer.SanitizeObservedError(failure, "UNKNOWN", status));
            }
            else if (status >= 400)
            {
                store.RecordErrorIfMissing(correlation.RequestId, FallbackError(endpoint, status));
            }

            ObservedRequest? completed;
            if (store.IsStreamOwned(correlation.RequestId))
            {
                store.Complete(correlation.RequestId, status);
                completed = store.CompleteStream(correlation.RequestId, status);
            }
            else
            {
                completed = store.Complete(correlation.RequestId, status);
            }

            if (completed is not null)
            {
                consoleLog.WriteRequest(
                    completed,
                    context.Request.Method,
                    url,
                    correlation.CallerRequestId,
                    accountName);
            }
        }
    }

    private static Task CompleteStreamAtHeaders(object state)
    {
        var (store, requestId, context) = ((RequestActivityStore Store, string RequestId, HttpContext Context))state;
        if (store.IsStreamOwned(requestId))
        {
            store.Complete(requestId, context.Response.StatusCode);
        }

        return Task.CompletedTask;
    }

    private static string FallbackError(string endpoint, int status)
    {
        if (status == StatusCodes.Status404NotFound && endpoint == "unmatched")
        {
            return RequestErrorSanitizer.SanitizeObservedError(null, "NOT_FOUND", status);
        }

        if (status == StatusCodes.Status400BadRequest)
        {
            return RequestErrorSanitizer.SanitizeObservedError(null, "VALIDATION", status);
        }

        if (status == StatusCodes.Status504GatewayTimeout)
        {
            return RequestErrorSanitizer.SanitizeObservedError(null, "HTTP", status);
        }

        if (status >= 500)
        {
            return RequestErrorSanitizer.SanitizeObservedError(null, "UNKNOWN", status);
        }

        return RequestErrorSanitizer.SanitizeObservedError(null, "HTTP", status);
    }

    private static string BuildUrl(HttpContext context)
    {
        string scheme = context.Request.Scheme;
        HostString host = context.Request.Host;
        PathString basePath = context.Request.PathBase;
        PathString path = context.Request.Path;
        QueryString query = context.Request.QueryString;
        return $"{scheme}://{host}{basePath}{path}{query}";
    }
}
