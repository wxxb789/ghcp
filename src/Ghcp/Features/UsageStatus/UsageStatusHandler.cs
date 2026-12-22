using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ghcp.Features.ModelsList;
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

    public UsageStatusHandler(CopilotUsageClient usage)
    {
        ArgumentNullException.ThrowIfNull(usage);
        _usage = usage;
    }

    public async Task HandleAsync(HttpContext context)
    {
        using UpstreamTimeoutPolicy timeout = _usage.CreateTimeout(context.RequestAborted);
        try
        {
            using HttpResponseMessage response = await _usage.GetAsync(timeout.Token);
            await HandleResponseAsync(context, response, timeout.Token);
        }
        catch (Exception ex)
        {
            if (context.RequestAborted.IsCancellationRequested)
            {
                return;
            }

            if (context.Response.HasStarted)
            {
                context.Abort();
                return;
            }

            ProxyError error = ProxyErrorMapping.Map(ex)!;
            await ModelsListProjection.WriteErrorAsync(
                context, error.HttpStatus, error.Message, ProxyErrorBody.TypeFor(error), error.RetryAfter);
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
            catch (Exception error) when (IsAbortedBodyRead(error, cancellationToken, context.RequestAborted))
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
        catch (Exception error) when (IsAbortedBodyRead(error, cancellationToken, context.RequestAborted))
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

    // An aborted upstream read under the total deadline is a timeout, not an internal error;
    // a client abort keeps its own cancellation priority and is never reclassified.
    private static bool IsAbortedBodyRead(Exception error, CancellationToken deadline, CancellationToken clientAbort) =>
        (error is IOException or HttpRequestException or ObjectDisposedException
            or SocketException { SocketErrorCode: SocketError.OperationAborted or SocketError.Interrupted })
        && deadline.IsCancellationRequested
        && !clientAbort.IsCancellationRequested;
}
