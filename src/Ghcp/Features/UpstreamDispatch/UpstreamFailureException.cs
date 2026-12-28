using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Microsoft.Extensions.Primitives;

namespace Ghcp.Features.UpstreamDispatch;

/// <summary>
/// ghc-proxy's throwUpstreamError: passes through the upstream status and body when `error` is an
/// object or array; otherwise uses `{error:{message,type}}` with type by status. Carries retry-after.
/// </summary>
public sealed class UpstreamFailureException : Exception
{
    private UpstreamFailureException(
        string message,
        int statusCode,
        string body,
        string rawBody,
        string? retryAfter,
        UpstreamRecoveryRecord? recovery,
        Dictionary<string, StringValues>? diagnostics)
        : base(message)
    {
        StatusCode = statusCode;
        Body = body;
        RawBody = rawBody;
        RetryAfter = retryAfter;
        Recovery = recovery;
        _diagnostics = diagnostics;
    }

    private readonly Dictionary<string, StringValues>? _diagnostics;

    public int StatusCode { get; }

    public string Body { get; }

    /// <summary>The decoded upstream error body before the shared structured/fallback normalization.</summary>
    public string RawBody { get; }

    public string? RetryAfter { get; }

    public UpstreamRecoveryRecord? Recovery { get; }

    public static async Task<UpstreamFailureException> FromResponseAsync(
        string message,
        HttpResponseMessage response,
        CancellationToken cancellationToken,
        UpstreamRecoveryRecord? recovery = null)
    {
        ArgumentNullException.ThrowIfNull(response);

        int status = (int)response.StatusCode;
        byte[] rawBytes;
        try
        {
            rawBytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
        }
        // InvalidDataException covers a corrupt gzip/deflate/brotli error body: an unreadable
        // payload must not turn the upstream status (for example a capacity 529) into a local 500.
        catch (Exception ex) when (ex is HttpRequestException or IOException or ObjectDisposedException
            or TimeoutException or OperationCanceledException or InvalidOperationException or InvalidDataException
            or SocketException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            rawBytes = [];
        }

        string rawText = DecodeUtf8(rawBytes);
        string body = rawText.Length > 0 && IsStructured(rawText)
            ? rawText
            : Fallback(TrimFallback(rawText, message), status);

        Dictionary<string, StringValues>? diagnostics = null;
        CaptureDiagnostics(response.Headers, ref diagnostics);
        CaptureDiagnostics(response.Content.Headers, ref diagnostics);
        return new UpstreamFailureException(message, status, body, rawText, ReadRetryAfter(response), recovery, diagnostics);
    }

    public static void CopyDiagnosticHeaders(Exception error, HttpResponse response)
    {
        if (error is TerminalCapacityException { InnerException: { } source })
        {
            error = source;
        }

        if (error is UpstreamFailureException { _diagnostics: { } diagnostics })
        {
            foreach (var header in diagnostics)
            {
                response.Headers[header.Key] = header.Value;
            }
        }
    }

    /// <summary>Copies the post-0016a diagnostic-header set from a successful upstream response.</summary>
    public static void CopyDiagnosticHeaders(HttpResponseMessage upstream, HttpResponse response)
    {
        ArgumentNullException.ThrowIfNull(upstream);
        ArgumentNullException.ThrowIfNull(response);
        CopyDiagnostics(upstream.Headers, response);
        CopyDiagnostics(upstream.Content.Headers, response);
    }

    private static void CopyDiagnostics(HttpHeaders headers, HttpResponse response)
    {
        foreach (var header in headers.NonValidated)
        {
            string name = header.Key;
            if (!IsDiagnosticHeader(name))
            {
                continue;
            }

            response.Headers[name] = header.Value.Count == 1
                ? new StringValues(header.Value.ToString())
                : new StringValues(header.Value.ToArray());
        }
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
        response.Headers.NonValidated.TryGetValues("retry-after", out var values)
            ? values.FirstOrDefault()
            : null;

    private static void CaptureDiagnostics(HttpHeaders headers, ref Dictionary<string, StringValues>? diagnostics)
    {
        foreach (var header in headers.NonValidated)
        {
            string name = header.Key;
            if (IsDiagnosticHeader(name))
            {
                diagnostics ??= new(StringComparer.OrdinalIgnoreCase);
                diagnostics[name] = header.Value.Count == 1
                    ? new StringValues(header.Value.ToString())
                    : new StringValues(header.Value.ToArray());
            }
        }
    }

    private static bool IsDiagnosticHeader(string name) =>
        name.Equals("retry-after", StringComparison.OrdinalIgnoreCase)
        || name.Equals("x-github-request-id", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("x-ratelimit-", StringComparison.OrdinalIgnoreCase);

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
