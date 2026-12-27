using Ghcp.Kernel.RequestLog;

namespace Ghcp.Features.RequestCorrelation;

/// <summary>Per-request correlation identity and reference log sanitizers.</summary>
public sealed record RequestCorrelation(string RequestId, string? CallerRequestId, string ResponseRequestId)
{
    public const string HeaderName = "x-request-id";

    /// <summary>
    /// Creates a new correlation record from the raw x-request-id header value:
    /// null when absent, empty string when present-but-empty.
    /// </summary>
    public static RequestCorrelation Create(string? rawHeader)
    {
        string requestId = Guid.NewGuid().ToString("D");
        string? caller = string.IsNullOrEmpty(rawHeader) ? null : rawHeader;
        string responseRequestId = rawHeader ?? requestId;
        return new RequestCorrelation(requestId, caller, responseRequestId);
    }

    public static string? SanitizeCallerRequestId(string? value)
        => RequestLogSanitizer.SanitizeCallerRequestId(value);

    public static string SanitizeAccountName(string? value)
        => RequestLogSanitizer.SanitizeAccountName(value);
}
