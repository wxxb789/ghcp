namespace Ghcp.Features.GhcpConfiguration;

/// <summary>The normalized `accountRouting` object (Goal 0013 consumes it).</summary>
public sealed record AccountRoutingConfig(
    string BaseHostname,
    string DefaultAccount,
    IReadOnlyDictionary<string, string> Hostnames);
