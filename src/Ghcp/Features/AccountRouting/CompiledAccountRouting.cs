namespace Ghcp.Features.AccountRouting;

/// <summary>The normalized account routing table compiled against the credential account names.</summary>
public sealed record CompiledAccountRouting(
    string BaseHostname,
    string DefaultAccount,
    IReadOnlyDictionary<string, string> Hostnames,
    IReadOnlyDictionary<string, AccountTargetKind> Kinds);
