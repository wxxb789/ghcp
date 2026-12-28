using Ghcp.Features.AccountRouting;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.M365Target;

namespace Ghcp.Features.StartCommand;

public static partial class StartCommand
{
    private static RoutedM365Settings BuildM365Settings(M365Config? config, string? mscAuthAccount) =>
        new(
            M365TargetConfiguration.BrokerOptionsFor(config, mscAuthAccount),
            M365TargetConfiguration.EndpointFor(config));

    private static AccountRoutingConfig M365OnlyRoutingTable() =>
        new(
            "localhost",
            AccountRoutingCompiler.ReservedM365Target,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["m365.localhost"] = AccountRoutingCompiler.ReservedM365Target,
            });
}
