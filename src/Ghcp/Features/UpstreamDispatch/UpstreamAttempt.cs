using Ghcp.Features.UpstreamRecovery;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.UpstreamCredentials;

namespace Ghcp.Features.UpstreamDispatch;

public sealed record UpstreamAttempt(
    IUpstreamBearerSource BearerSource,
    HttpMethod Method,
    string Path,
    ReadOnlyMemory<byte>? Body,
    IReadOnlyDictionary<string, string>? Headers,
    UpstreamRetryClass RetryClass,
    string? EffectiveModel = null,
    UpstreamRecoveryRecord? Recovery = null,
    UpstreamTimeoutPolicy? Timeout = null,
    bool FallbackAttempt = false,
    bool OfferLocalModelCooldown = false,
    string? ApiVersion = null,
    string? DefaultError = null,
    Func<UpstreamFailedPayload, CancellationToken, ValueTask>? OnFailedPayload = null)
{
    internal static bool CanReplayStatus(UpstreamRetryClass retryClass, int status) => retryClass switch
    {
        UpstreamRetryClass.Capacity => UpstreamRecoveryPolicy.IsCapacity(status),
        UpstreamRetryClass.EffectFree => UpstreamRecoveryPolicy.IsTransient(status),
        _ => false,
    };
}
