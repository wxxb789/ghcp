using System.Text;
using System.Text.Json;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.UpstreamDispatch;

/// <summary>
/// ghc-proxy's throwUpstreamError: passes through the upstream status and body when `error` is an
/// object or array; otherwise uses `{error:{message,type}}` with type by status. Carries retry-after.
/// </summary>
public sealed class UpstreamFailureException : Exception
{
    private UpstreamFailureException(string message, int statusCode, string body, string? retryAfter)
        : base(message)
    {
        StatusCode = statusCode;
        Body = body;
        RetryAfter = retryAfter;
    }

    public int StatusCode { get; }

    public string Body { get; }

    public string? RetryAfter { get; }

    public static async Task<UpstreamFailureException> FromResponseAsync(
        string message,
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);

        int status = (int)response.StatusCode;
        byte[] rawBytes;
        try
        {
            rawBytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or ObjectDisposedException
            or TimeoutException or OperationCanceledException or InvalidOperationException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            rawBytes = [];
        }

        string rawText = DecodeUtf8(rawBytes);
        string body = rawText.Length > 0 && IsStructured(rawText)
            ? rawText
            : Fallback(TrimFallback(rawText, message), status);

        return new UpstreamFailureException(message, status, body, ReadRetryAfter(response));
    }

    public static string ErrorType(int status) =>
        status switch
        {
            429 => "rate_limit_error",
            529 => "overloaded_error",
            _ => "upstream_error",
        };

    private static bool IsStructured(string text)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 1024 });
            JsonElement root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("error", out JsonElement error)
                && error.ValueKind is JsonValueKind.Object or JsonValueKind.Array;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            // A lone UTF-16 surrogate in an object key makes TryGetProperty throw on unescape; the
            // body cannot be confirmed as structured, so it takes the fallback envelope.
            return false;
        }
    }

    private static string? ReadRetryAfter(HttpResponseMessage response) =>
        response.Headers.TryGetValues("retry-after", out IEnumerable<string>? values)
            ? values.FirstOrDefault()
            : null;

    private static string DecodeUtf8(byte[] bytes)
    {
        ReadOnlySpan<byte> span = bytes;
        if (span.StartsWith("\uFEFF"u8))
        {
            span = span[3..];
        }

        return Encoding.UTF8.GetString(span);
    }

    private static string TrimFallback(string text, string fallback)
    {
        // ECMAScript trim applies only after structured parsing, with a different set from .NET.
        int start = 0;
        int end = text.Length;
        while (start < end && SubagentMarkerText.IsJsWhitespace(text[start]))
        {
            start++;
        }

        while (end > start && SubagentMarkerText.IsJsWhitespace(text[end - 1]))
        {
            end--;
        }

        return start == end ? fallback : text[start..end];
    }

    private static string Fallback(string message, int status) =>
        Encoding.UTF8.GetString(ProxyErrorBody.Encode(message, ErrorType(status)));
}
