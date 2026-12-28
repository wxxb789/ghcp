namespace Ghcp.Kernel.RequestBody;

/// <summary>Request-body caps shared by the JSON pipelines and the multipart image edit parser.</summary>
public static class RequestLimits
{
    /// <summary>Global JSON cap and Kestrel's MaxRequestBodySize; raises Kestrel's 30,000,000 default.</summary>
    public const int JsonBytes = 32 * 1024 * 1024;

    /// <summary>Multipart image edit cap; applied through the endpoint feature and bounded lease reads.</summary>
    // 0014a: only /images/edits and /v1/images/edits with multipart content type may read this much.
    // Kestrel's global limit stays JsonBytes; the per-request feature raises it before the body read.
    public const int MultipartImageBytes = 64 * 1024 * 1024;

    public const string TooLargeMessage = "Request body too large.";
}
