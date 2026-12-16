using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Ghcp.Features.UpstreamDispatch;

/// <summary>
/// ghc-proxy's throwUpstreamError: the upstream status with a structured `{error:{...}}` body passed
/// through, otherwise `{error:{message,type}}` with type by status. retry-after is carried over.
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
        string rawText;
        try
        {
            rawText = await response.Content.ReadAsStringAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or ObjectDisposedException)
        {
            rawText = string.Empty;
        }

        string body = string.IsNullOrWhiteSpace(rawText)
            ? Fallback(message, status)
            : IsStructured(rawText)
                ? rawText
                : Fallback(rawText.Trim(), status);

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
            using JsonDocument document = JsonDocument.Parse(text);
            JsonElement root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("error", out JsonElement error)
                && error.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? ReadRetryAfter(HttpResponseMessage response) =>
        response.Headers.TryGetValues("retry-after", out IEnumerable<string>? values)
            ? values.FirstOrDefault()
            : null;

    private static string Fallback(string message, int status)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("error");
            writer.WriteString("message", message);
            writer.WriteString("type", ErrorType(status));
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
