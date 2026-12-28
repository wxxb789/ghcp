using Ghcp.Features.AccountRouting;
using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.Features.AccountRegistry;

/// <summary>The atomic routing and `m365` config change persisted by one M365 target mutation.</summary>
public sealed record M365TargetUpdate(AccountRoutingUpdate? Routing, M365ConfigUpdate? Config);
