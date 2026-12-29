using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ghcp.Platform;

/// <summary>
/// ui-e2e only (compiled only for `-p:GhcpE2eSeams=true`, absent from release builds): replaces the
/// platform M365 broker chain with deterministic fakes when the browser harness opts in.
/// </summary>
public static partial class PlatformRegistration
{
    static partial void AddE2eSeams(IServiceCollection services, IPlatformEnvironment environment, TimeProvider time)
    {
        if (!string.Equals(environment.GetVariable(E2eM365CatalogHandler.SwitchVariable), "1", StringComparison.Ordinal))
        {
            return;
        }

        services.RemoveAll<IM365TokenBroker>();
        services.AddSingleton<IM365TokenBroker>(_ => new E2eM365TokenBroker("winrt", serving: false, time));
        services.AddSingleton<IM365TokenBroker>(_ => new E2eM365TokenBroker("msal", serving: true, time));
    }
}
