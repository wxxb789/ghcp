using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.M365BrokerCredential;

namespace Ghcp.Features.M365Target;

/// <summary>Binds `config.json` `m365.*` and the `--msc-auth-account` flag into target options.</summary>
public static class M365TargetConfiguration
{
    public static Uri EndpointFor(M365Config? config) => M365TargetEndpoints.Selected(config);

    public static M365BrokerOptions BrokerOptionsFor(M365Config? config, string? mscAuthAccount = null) =>
        new(
            config?.AuthBackends ?? M365BrokerOptions.Default.AuthBackends,
            mscAuthAccount,
            config?.Account,
            config?.Upn);
}
