using System.Text.Json;
using Ghcp.Features.ModelCatalog;

namespace Ghcp.Features.ModelResolution;

/// <summary>The resolved model plus the wire-eligibility and shaping predicates.</summary>
public sealed class ModelProfile
{
    public ModelProfile(CopilotModel? model, ModelResolutionReason resolutionReason = ModelResolutionReason.Exact)
    {
        Model = model;
        ResolutionReason = resolutionReason;
    }

    public CopilotModel? Model { get; }

    public ModelResolutionReason ResolutionReason { get; }

    public string? ModelId =>
        Model?.Id.ValueKind == JsonValueKind.String
            ? Model.Id.GetString()
            : null;

    public bool IsReasoningModel => ReasoningEffort.Count > 0;

    public bool IsImageOnly => ModelResolver.IsImageOnly(Model);

    public bool SupportsEndpoint(string endpoint) =>
        Model is not null && global::Ghcp.Features.ModelCatalog.ModelCatalog.SupportsEndpoint(Model, endpoint);

    public bool SupportsOutputConfig => CopilotModelQuirks.SupportsOutputConfig(Model);

    public bool SupportsStructuredOutputs => CopilotModelQuirks.SupportsStructuredOutputs(Model);

    public bool? AdvertisesToolCalls => Model?.Capabilities?.Supports?.ToolCalls;

    public bool? AdvertisesParallelToolCalls => Model?.Capabilities?.Supports?.ParallelToolCalls;

    public bool? AdvertisesStreaming => Model?.Capabilities?.Supports?.Streaming;

    public bool? AdvertisesVision => Model?.Capabilities?.Supports?.Vision;

    public bool? AdvertisesStructuredOutputs => Model?.Capabilities?.Supports?.StructuredOutputs;

    public IReadOnlyList<string>? AdvertisedReasoningEffort => Model?.Capabilities?.Supports?.ReasoningEffort;

    public bool SupportsAdaptiveThinking => CopilotModelQuirks.SupportsAdaptiveThinking(Model);

    public IReadOnlyList<string> ReasoningEffort => CopilotModelQuirks.ReasoningEffort(Model);

    public double? MaxOutputTokens
    {
        get
        {
            JsonElement limit = Model?.Capabilities?.Limits?.MaxOutputTokens ?? default;
            return limit.ValueKind == JsonValueKind.Number && limit.TryGetDouble(out double value)
                ? value
                : null;
        }
    }

    public double? MaxPromptTokens
    {
        get
        {
            JsonElement limit = Model?.Capabilities?.Limits?.MaxPromptTokens ?? default;
            return limit.ValueKind == JsonValueKind.Number
                && limit.TryGetDouble(out double value)
                && double.IsFinite(value)
                && value > 0
                    ? value
                    : null;
        }
    }
}
