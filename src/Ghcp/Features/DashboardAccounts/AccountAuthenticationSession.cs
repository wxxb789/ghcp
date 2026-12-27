using System.Text.Json.Serialization;

namespace Ghcp.Features.DashboardAccounts;

/// <summary>The public device-auth session shape: no token, controller, task or reservation internals.</summary>
public sealed class AccountAuthenticationSession
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("state")]
    public required string State { get; init; }

    [JsonPropertyName("accountName")]
    public required string AccountName { get; init; }

    [JsonPropertyName("hostname")]
    public required string Hostname { get; init; }

    [JsonPropertyName("authorization")]
    public required AccountDeviceAuthorization Authorization { get; init; }

    [JsonPropertyName("message")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Message { get; init; }
}
