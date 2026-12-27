using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardOverview;

public sealed class DashboardOverviewAccounts
{
    [JsonPropertyName("currentAccount")]
    public required string CurrentAccount { get; init; }

    [JsonPropertyName("defaultAccount")]
    public required string DefaultAccount { get; init; }

    [JsonPropertyName("totalAccounts")]
    public int TotalAccounts { get; init; }
}
