using Ghcp.Features.CopilotTokenExchange;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Features.UpstreamDispatch;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Features.AccountRouting;

/// <summary>Legacy single-account components resolved from Hosting services, preserving DI overrides.</summary>
public sealed record RoutedLegacyRuntime(
    CopilotBearerSource Bearer,
    ModelCatalogCache Catalog,
    UpstreamAdmissionQueue Queue,
    UpstreamDispatcher Dispatcher,
    string? GitHubLogin = null);
