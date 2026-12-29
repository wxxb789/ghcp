using Ghcp.Platform;

namespace Ghcp.Features.UpstreamDispatch;

/// <summary>
/// ui-e2e only (compiled only for `-p:GhcpE2eSeams=true`, absent from release builds): answers the
/// built-in M365 gateway GETs with a canonical catalog so the dashboard can register the target
/// hermetically. Every other request passes through.
/// </summary>
public static partial class CopilotHttpClientSetup
{
    static partial void AddE2eSeams(IServiceCollection services) =>
        services.AddHttpClient(ClientName).AddHttpMessageHandler(provider =>
            new E2eM365CatalogHandler(provider.GetRequiredService<IPlatformEnvironment>()));
}
