using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.UpstreamRecovery;

public static class UpstreamRecoveryErrors
{
    public static ProxyErrorException LocalCapacity(int status, string? retryAfter = null) => new(new ProxyError(
        ProxyErrorKind.LocalCapacity,
        status,
        status switch
        {
            429 => "The upstream account is temporarily rate limited.",
            529 => "The selected upstream model is temporarily overloaded.",
            _ => "The upstream recovery budget was exhausted.",
        },
        RetryAfter: retryAfter));

    internal static ProxyErrorException FromPreviousStatus(int status, string? retryAfter) =>
        status is 429 or 529 or 504
            ? LocalCapacity(status, retryAfter)
            : new(new ProxyError(
                ProxyErrorKind.UpstreamError,
                status,
                $"The last upstream attempt failed with status {status}.",
                RetryAfter: retryAfter));
}
