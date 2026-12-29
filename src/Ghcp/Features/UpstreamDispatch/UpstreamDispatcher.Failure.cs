using System.Text.Json;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.UpstreamDispatch;

/// <summary>
/// The terminal failure block: one normalized failure, one optional shaped-payload hook, one throw.
/// Split out of <see cref="UpstreamDispatcher"/> to keep both files under the 800-line ratchet.
/// </summary>
public sealed partial class UpstreamDispatcher
{
    private static async Task<Exception> TerminalFailureAsync(
        UpstreamAttempt attempt,
        HttpResponseMessage response,
        int status,
        bool capacity,
        string? retryAfter,
        string? sourceRetryAfter,
        string defaultError,
        UpstreamRecoveryRecord recovery,
        CancellationToken token)
    {
        if (capacity && retryAfter != sourceRetryAfter)
        {
            response.Headers.Remove("retry-after");
            response.Headers.TryAddWithoutValidation("retry-after", retryAfter);
        }

        UpstreamFailureException failure = await UpstreamFailureException.FromResponseAsync(
            defaultError, response, token, recovery);
        token.ThrowIfCancellationRequested();

        // Retried attempts never reach this line; a null/absent body and a null hook are both no-ops.
        if (attempt.OnFailedPayload is { } onFailedPayload && attempt.Body is { } body)
        {
            await onFailedPayload(new UpstreamFailedPayload(status, body, FailedPayloadMessage(failure, defaultError)), token);
        }

        return status == 529 ? new TerminalCapacityException(failure, recovery) : failure;
    }

    /// <summary>
    /// The reference's dump error message: the upstream body's string <c>error.message</c> when present,
    /// otherwise the dispatcher default. The raw body is used so normalization cannot invent text.
    /// </summary>
    private static string FailedPayloadMessage(UpstreamFailureException failure, string defaultError)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(failure.RawBody);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("error", out JsonElement error)
                && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("message", out JsonElement message)
                && message.ValueKind == JsonValueKind.String
                && message.GetString() is { } text)
            {
                return text;
            }
        }
        catch (JsonException)
        {
        }

        return defaultError;
    }
}
