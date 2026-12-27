using System.Text.Json.Serialization;
using Ghcp.Kernel.DashboardWire;

namespace Ghcp.Features.DashboardAccounts;

public sealed class DashboardAccountsResponse : DashboardEnvelope
{
    [JsonPropertyName("baseHostname")]
    public required string BaseHostname { get; init; }

    [JsonPropertyName("defaultAccount")]
    public required string DefaultAccount { get; init; }

    [JsonPropertyName("routingEnabled")]
    public bool RoutingEnabled { get; init; }

    [JsonPropertyName("accounts")]
    public required IReadOnlyList<DashboardAccount> Accounts { get; init; }
}
