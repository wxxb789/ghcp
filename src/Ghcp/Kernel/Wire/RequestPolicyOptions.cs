namespace Ghcp.Kernel.Wire;

/// <summary>The Goal 0011b request-shaping policy values, built once from the runtime options.</summary>
public sealed record RequestPolicyOptions
{
    private static readonly IReadOnlyDictionary<string, string> EmptyEfforts =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public static RequestPolicyOptions Default { get; } = new();

    public bool AcceptToolReference { get; init; }

    public IReadOnlyDictionary<string, string> ModelReasoningEfforts { get; init; } = EmptyEfforts;

    public bool ResponsesApiAutoCompactInput { get; init; }

    public bool ResponsesApiAutoContextManagement { get; init; }

    public IReadOnlyList<string> ResponsesApiContextManagementModels { get; init; } = Array.Empty<string>();

    public IReadOnlyList<ResponseParameterFilterRule> ResponsesApiParameterFilters { get; init; } =
        Array.Empty<ResponseParameterFilterRule>();

    public bool ResponsesApiParameterFiltersReplaceDefault { get; init; }

    public string GetModelReasoningEffort(string modelId) =>
        ModelReasoningEfforts.TryGetValue(modelId, out string? effort) ? effort : "high";
}
