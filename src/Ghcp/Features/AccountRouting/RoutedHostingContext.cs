using Ghcp.Features.RequestGuard;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Kernel.UpstreamCredentials;
using Microsoft.Extensions.Logging;

namespace Ghcp.Features.AccountRouting;

/// <summary>
/// The process-wide services and shared switches Hosting hands to the routed startup composition.
/// Approval gate, HTTP clients, clock, editor version and logger factory are shared; every
/// per-target component is constructed by the composition itself.
/// </summary>
public sealed record RoutedHostingContext(
    IHttpClientFactory HttpClientFactory,
    ILoggerFactory LoggerFactory,
    TimeProvider TimeProvider,
    EditorVersionSource EditorVersion,
    bool ShowToken,
    TextWriter ConsoleOut,
    IServiceProvider Services,
    IUpstreamAdmissionObserver? AdmissionObserver,
    ManualApprovalGate? ApprovalGate = null);
