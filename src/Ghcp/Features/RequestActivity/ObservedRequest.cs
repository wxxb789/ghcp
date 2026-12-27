using System.Text.Json.Serialization;

namespace Ghcp.Features.RequestActivity;

/// <summary>One observed request: bounded, sanitized metadata only; never tokens, prompts or bodies.</summary>
public sealed class ObservedRequest
{
    [JsonPropertyName("requestId")]
    public required string RequestId { get; init; }

    [JsonPropertyName("accountName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AccountName { get; init; }

    [JsonPropertyName("method")]
    public required string Method { get; init; }

    [JsonPropertyName("endpoint")]
    public required string Endpoint { get; init; }

    [JsonPropertyName("state")]
    public required ObservedRequestState State { get; init; }

    [JsonPropertyName("startedAt")]
    public required string StartedAt { get; init; }

    [JsonPropertyName("durationMs")]
    public long DurationMs { get; init; }

    [JsonPropertyName("status")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Status { get; init; }

    [JsonPropertyName("requestedModel")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RequestedModel { get; init; }

    [JsonPropertyName("effectiveModel")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EffectiveModel { get; init; }

    [JsonPropertyName("modelTransforms")]
    public IReadOnlyList<ObservedModelTransform> ModelTransforms { get; init; } = [];

    [JsonPropertyName("selectedStrategy")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SelectedStrategy { get; init; }

    [JsonPropertyName("effects")]
    public IReadOnlyList<ObservedEffect> Effects { get; init; } = [];

    [JsonPropertyName("errorSummary")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ErrorSummary { get; init; }

    [JsonPropertyName("path")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ObservedRequestPath? Path { get; init; }
}
