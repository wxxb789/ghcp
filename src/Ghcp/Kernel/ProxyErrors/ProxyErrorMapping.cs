using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.RequestBody;
using Ghcp.Kernel.UpstreamCredentials;
using Microsoft.AspNetCore.Http;

namespace Ghcp.Kernel.ProxyErrors;

/// <summary>
/// The single terminal exception-to-ProxyError mapping (canonical-ir.md section 3). Total for every
/// non-aborted failure, so no exception escapes a generative or fallback route.
/// </summary>
public static class ProxyErrorMapping
{
    public const string TimeoutMessage = "Upstream request timed out before a response was received.";
    public const string MissingTokenMessage = "Copilot token not found";
    public const string InternalMessage = "Internal server error";

    public static ProxyError? Map(Exception exception, bool clientAborted = false)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (exception is TerminalCapacityException { InnerException: { } source })
        {
            exception = source;
        }

        if (clientAborted && exception is OperationCanceledException)
        {
            return null;
        }

        if (exception is ProxyErrorException proxyError)
        {
            return proxyError.Error;
        }

        if (exception is UpstreamFailureException failure)
        {
            return new ProxyError(
                ProxyErrorKind.UpstreamError,
                failure.StatusCode,
                ExtractMessage(failure),
                RetryAfter: failure.RetryAfter,
                UpstreamBody: Encoding.UTF8.GetBytes(failure.Body));
        }

        if (IsTimeoutLike(exception))
        {
            return new ProxyError(ProxyErrorKind.Timeout, 504, TimeoutMessage);
        }

        if (exception is CopilotBearerUnavailableException)
        {
            return new ProxyError(ProxyErrorKind.Internal, 500, MissingTokenMessage);
        }

        if (exception is UpstreamTargetUnavailableException unavailable)
        {
            return new ProxyError(
                ProxyErrorKind.LocalRefusal,
                503,
                $"The Microsoft 365 target is unavailable: {unavailable.Cause}");
        }

        if (exception is BadHttpRequestException badRequest)
        {
            string message = badRequest.StatusCode == StatusCodes.Status413PayloadTooLarge
                ? RequestLimits.TooLargeMessage
                : badRequest.Message;
            return ProxyError.InvalidRequest(badRequest.StatusCode, message);
        }

        if (exception is HttpRequestException or IOException or SocketException)
        {
            return ProxyError.Internal(exception.Message);
        }

        return ProxyError.Internal(InternalMessage);
    }

    public static bool IsTimeoutLike(Exception exception) => IsTimeoutLike(exception, 0);

    private static bool IsTimeoutLike(Exception exception, int depth)
    {
        if (depth > 16)
        {
            return false;
        }

        switch (exception)
        {
            case TimeoutException:
            case OperationCanceledException:
                return true;
            case SocketException socketException when socketException.SocketErrorCode == SocketError.TimedOut:
                return true;
            case AggregateException aggregate:
                foreach (Exception inner in aggregate.InnerExceptions)
                {
                    if (IsTimeoutLike(inner, depth + 1))
                    {
                        return true;
                    }
                }

                return false;
        }

        if (exception is HttpRequestException or IOException)
        {
            return exception.InnerException is { } innerException && IsTimeoutLike(innerException, depth + 1);
        }

        return false;
    }

    private static string ExtractMessage(UpstreamFailureException failure)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(failure.Body);
            JsonElement root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("error", out JsonElement error)
                && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("message", out JsonElement message)
                && message.ValueKind == JsonValueKind.String)
            {
                return message.GetString() ?? failure.Message;
            }
        }
        catch (JsonException)
        {
        }
        catch (InvalidOperationException)
        {
        }

        return failure.Message;
    }
}
