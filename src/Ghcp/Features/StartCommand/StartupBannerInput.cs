using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.Features.StartCommand;

public sealed record StartupBannerInput(
    string Version,
    string Account,
    string Endpoint,
    string DashboardUrl,
    string LocalProxy,
    ModelFallbackValues Fallbacks);
