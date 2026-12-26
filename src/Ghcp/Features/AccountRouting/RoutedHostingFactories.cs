using Ghcp.Features.RequestGuard;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Features.UpstreamDispatch;

namespace Ghcp.Features.AccountRouting;

/// <summary>Per-target dispatcher and rate-limiter factories built by Hosting from resolved options.</summary>
public sealed record RoutedHostingFactories(
    Func<UpstreamAdmissionQueue, UpstreamDispatcher> CreateDispatcher,
    Func<RequestRateLimiter> CreateRateLimiter);
