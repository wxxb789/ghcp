using Ghcp.Features.AccountRouting;
// Bind policy takes primitive routing fields so this slice does not depend on GhcpConfiguration.
using Ghcp.Kernel.LoopbackPeer;

namespace Ghcp.Features.M365TargetGate;

/// <summary>The M365-only listener rule: always bind loopback and warn about an ignored non-loopback host.</summary>
public static class M365TargetGateBind
{
    public const string LoopbackHost = "127.0.0.1";

    public static bool IsM365OnlyRouting(CompiledAccountRouting? routing)
    {
        if (routing is null || routing.Kinds.Count == 0)
        {
            return false;
        }

        foreach (AccountTargetKind kind in routing.Kinds.Values)
        {
            if (kind != AccountTargetKind.M365)
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsM365OnlyRouting(string? defaultAccount, IEnumerable<string>? hostnames) =>
        string.Equals(defaultAccount, AccountRoutingCompiler.ReservedM365Target, StringComparison.Ordinal)
        && hostnames is not null
        && hostnames.All(name =>
            string.Equals(name, AccountRoutingCompiler.ReservedM365Target, StringComparison.Ordinal));

    public static string ResolveHost(string? configuredHost, bool loopbackOnly)
    {
        if (loopbackOnly)
        {
            return LoopbackHost;
        }

        return string.IsNullOrWhiteSpace(configuredHost) ? LoopbackHost : configuredHost.Trim();
    }

    public static string? Warning(string? rawHost, bool loopbackOnly)
    {
        if (!loopbackOnly || string.IsNullOrWhiteSpace(rawHost) || LoopbackPeer.IsLoopbackHostname(rawHost))
        {
            return null;
        }

        return $"Ignoring --host {AccountRoutingCompiler.Quote(rawHost)}: an M365-only target listens on 127.0.0.1 because its credential is bound to this machine.";
    }
}
