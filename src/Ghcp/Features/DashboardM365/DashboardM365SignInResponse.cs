using System.Text.Json.Serialization;
using Ghcp.Kernel.DashboardWire;

namespace Ghcp.Features.DashboardM365;

public sealed class DashboardM365SignInResponse : DashboardEnvelope
{
    [JsonPropertyName("account")]
    public required DashboardM365Account Account { get; init; }
}
