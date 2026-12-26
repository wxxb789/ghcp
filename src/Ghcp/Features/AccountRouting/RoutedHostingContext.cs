using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.RequestGuard;
using Ghcp.Features.UpstreamAdmission;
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
    string EditorVersion,
    CopilotAccountType AccountType,
    bool ShowToken,
    TextWriter ConsoleOut,
    TextWriter ConsoleError,
    IUpstreamAdmissionObserver? AdmissionObserver,
    ManualApprovalGate? ApprovalGate);
