using System.Text.Json.Serialization;
using Ghcp.Kernel.DashboardWire;

namespace Ghcp.Features.DashboardAccounts;

public sealed class DashboardAccountAuthenticationResponse : DashboardEnvelope
{
    [JsonPropertyName("authentication")]
    public required AccountAuthenticationSession Authentication { get; init; }
}
