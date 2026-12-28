using System.Text.Json.Serialization;
using Ghcp.Kernel.DashboardWire;

namespace Ghcp.Features.DashboardM365;

public sealed class DashboardM365ProbeResponse : DashboardEnvelope
{
    [JsonPropertyName("platformSupported")]
    public bool PlatformSupported { get; init; }

    [JsonPropertyName("helperAvailable")]
    public bool HelperAvailable { get; init; }

    [JsonPropertyName("accountCount")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AccountCount { get; init; }

    [JsonPropertyName("accounts")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<DashboardM365Account>? Accounts { get; init; }

    [JsonPropertyName("failedStep")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FailedStep { get; init; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Error { get; init; }
}
