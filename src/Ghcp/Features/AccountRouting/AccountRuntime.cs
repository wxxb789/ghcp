using Ghcp.Features.M365Target;
using Ghcp.Features.RequestGuard;
using Ghcp.Features.ResponsesEmulator;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.InboundGuard;
using Ghcp.Kernel.UpstreamCredentials;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Features.AccountRouting;

/// <summary>
/// One isolated route target (`src/state/account-runtime.ts` <c>AccountRuntime</c>): its own bearer,
/// catalog, admission queue, dispatcher, rate limiter and guard chain. Everything process-wide
/// (HTTP client factory, clock, approval gate, options, codecs) stays outside.
/// </summary>
public sealed class AccountRuntime
{
    public required string Name { get; init; }

    public required AccountTargetKind TargetKind { get; init; }

    public string? Hostname { get; init; }

    public bool IsDefault { get; init; }

    public string AccountType { get; init; } = "individual";

    public string? GitHubLogin { get; set; }

    public DateTimeOffset? GitHubValidatedAt { get; set; }

    public string? GitHubToken { get; init; }

    public Uri? GitHubApiBaseUrl { get; init; }

    public string? GheDomain { get; init; }

    public required IUpstreamBearerSource Bearer { get; init; }

    public required ModelCatalogCache Catalog { get; init; }

    public required UpstreamAdmissionQueue Queue { get; init; }

    public required UpstreamDispatcher Dispatcher { get; init; }

    public RequestRateLimiter? Limiter { get; init; }

    public IRequestGuard? Guard { get; init; }

    /// <summary>Per-target Responses emulator state; null while the emulator is disabled.</summary>
    public ResponsesEmulatorState? ResponsesEmulator { get; init; }

    /// <summary>The M365 target availability/model snapshot; null for GitHub targets.</summary>
    public M365TargetState? M365 { get; init; }

    public override string ToString() => $"AccountRuntime({Name})";
}
