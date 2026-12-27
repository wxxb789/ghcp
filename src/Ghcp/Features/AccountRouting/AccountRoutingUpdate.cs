using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.Features.AccountRouting;

/// <summary>
/// A routing change one process computed from its committed table: <c>Previous</c> is that table,
/// absent when the change first enables routing (<c>src/lib/account-routing.ts:106-111</c>).
/// </summary>
public sealed record AccountRoutingUpdate(AccountRoutingConfig Next, AccountRoutingConfig? Previous = null);
