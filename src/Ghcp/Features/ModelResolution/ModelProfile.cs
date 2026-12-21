using System.Text.Json;
using Ghcp.Features.ModelCatalog;

namespace Ghcp.Features.ModelResolution;

/// <summary>The resolved model plus the wire-eligibility and shaping predicates.</summary>
public sealed class ModelProfile
{
    public ModelProfile(CopilotModel? model)
    {
        Model = model;
    }

    public CopilotModel? Model { get; }

    public string? ModelId =>
        Model?.Id.ValueKind == JsonValueKind.String
            ? Model.Id.GetString()
            : null;

    public bool IsReasoningModel => ReasoningEffort.Count > 0;

    public bool SupportsEndpoint(string endpoint) =>
        Model is not null && global::Ghcp.Features.ModelCatalog.ModelCatalog.SupportsEndpoint(Model, endpoint);

    public bool SupportsOutputConfig => CopilotModelQuirks.SupportsOutputConfig(Model);

    public bool SupportsStructuredOutputs => CopilotModelQuirks.SupportsStructuredOutputs(Model);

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
}
