using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ghcp.Features.ModelsList;
using Ghcp.Features.RequestActivity;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.UsageStatus;

/// <summary>
/// ghc-proxy usage/handler.ts: GET {githubApiBaseUrl}/copilot_internal/user with the GitHub headers.
/// A 2xx body is relayed byte for byte after a JSON validity check (delta usage-json-lexemes);
/// upstream failures take the shared envelope with retry-after.
/// </summary>
public sealed class UsageStatusHandler
{
    private readonly CopilotUsageClient _usage;
    private readonly RequestActivityAccessor? _activity;

    public UsageStatusHandler(CopilotUsageClient usage, RequestActivityAccessor? activity = null)
    {
        ArgumentNullException.ThrowIfNull(usage);
        _usage = usage;
        _activity = activity;
    }

    public async Task HandleAsync(HttpContext context)
    {
        using UpstreamTimeoutPolicy timeout = _usage.CreateTimeout(context.RequestAborted);
        RequestActivityRecorder? recorder = _activity?.Current;
        try
        {
            using HttpResponseMessage response = await GetResponseAsync(timeout.Token, context.RequestAborted);
            await HandleResponseAsync(context, response, timeout.Token);
        }
        catch (Exception ex)
        {
            if (context.RequestAborted.IsCancellationRequested)
            {
                recorder?.MarkAborted();
                return;
            }

            if (context.Response.HasStarted)
            {
                context.Abort();
                return;
            }

            ProxyError error = ProxyErrorMapping.Map(ex)!;
            recorder?.RecordError(RequestErrorSanitizer.SanitizeObservedError(ex, "HTTP", error.HttpStatus));
            await ModelsListProjection.WriteErrorAsync(
                context, error.HttpStatus, error.Message, ProxyErrorBody.TypeFor(error), error.RetryAfter);
        }
    }

    // The headers wait is the other window where the deadline aborts the transport: a handler that
    // reports the aborted connection as a disposal or a bare socket error is still a timeout.
    private async Task<HttpResponseMessage> GetResponseAsync(CancellationToken cancellationToken, CancellationToken clientAbort)
    {
        try
        {
            return await _usage.GetAsync(cancellationToken);
        }
        catch (Exception error) when (IsAbortedTransport(error, cancellationToken, clientAbort))
        {
            throw new OperationCanceledException(error.Message, error, cancellationToken);
        }
    }

    private static async Task HandleResponseAsync(
        HttpContext context,
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            UpstreamFailureException failure;
            try
            {
                failure = await UpstreamFailureException.FromResponseAsync(
                    "Failed to get usage",
                    response,
                    cancellationToken);
            }
            catch (Exception error) when (IsAbortedTransport(error, cancellationToken, context.RequestAborted))
            {
                throw new OperationCanceledException(error.Message, error, cancellationToken);
            }

            // A deadline that expired while the error body was read ends as the timeout envelope,
            // never as the upstream status the read happened to complete with.
            cancellationToken.ThrowIfCancellationRequested();
            await ModelsListProjection.WriteBodyAsync(
                context,
                failure.StatusCode,
                Encoding.UTF8.GetBytes(failure.Body),
                failure.RetryAfter);
            return;
        }

        byte[] body;
        try
        {
            body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        }
        catch (Exception error) when (IsAbortedTransport(error, cancellationToken, context.RequestAborted))
        {
            throw new OperationCanceledException(error.Message, error, cancellationToken);
        }

        if (!IsValidJson(body))
        {
            // The deadline may have expired while the body was validated: report the timeout,
            // never a local 500 for a response that arrived in time.
            cancellationToken.ThrowIfCancellationRequested();
            await ModelsListProjection.WriteErrorAsync(
                context,
                500,
                "the usage response is not valid JSON",
                "error",
                retryAfter: null);
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        string contentType = response.Content.Headers.ContentType?.ToString() ?? "application/json";
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = contentType;
        await context.Response.Body.WriteAsync(body, context.RequestAborted);
    }

    private static bool IsValidJson(byte[] body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // An aborted upstream wait (headers or body) under the total deadline is a timeout, not an
    // internal error; a client abort keeps its own cancellation priority and is never reclassified.
    private static bool IsAbortedTransport(Exception error, CancellationToken deadline, CancellationToken clientAbort) =>
        (error is IOException or HttpRequestException or ObjectDisposedException
            or SocketException)
        && deadline.IsCancellationRequested
        && !clientAbort.IsCancellationRequested;
}
