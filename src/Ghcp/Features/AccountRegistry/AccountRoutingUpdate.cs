using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.Features.AccountRegistry;

public sealed record AccountRoutingUpdate(AccountRoutingConfig Next, AccountRoutingConfig? Previous = null);
