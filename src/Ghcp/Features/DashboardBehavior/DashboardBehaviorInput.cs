namespace Ghcp.Features.DashboardBehavior;

/// <summary>
/// Immutable startup behavior projection inputs plus the Hosting-supplied live routing delegate
/// invoked once per request under the selected runtime bind.
/// </summary>
public sealed class DashboardBehaviorInput
{
    public required Func<DashboardBehaviorLiveRouting> LiveModelRouting { get; init; }

    public IReadOnlyDictionary<string, string> OverloadFallbacks { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public bool ResponsesChatCompletionsFallback { get; init; }

    public bool FunctionApplyPatch { get; init; } = true;

    public bool CompactEnabled { get; init; }

    public string? CompactSmallModel { get; init; }

    public IReadOnlyList<KeyValuePair<string, string>> Rewrites { get; init; } = [];

    public bool ResponsesFiltersReplaceDefault { get; init; }

    public IReadOnlyList<DashboardBehaviorParameterFilter> ResponsesFilters { get; init; } = [];

    public int ResponsesOutputTokenFloor { get; init; } = 16;

    public IReadOnlyList<string> ChatMaxCompletionTokenModels { get; init; } = [];

    public bool ContextManagementEnabled { get; init; }

    public IReadOnlyList<string> ContextManagementModels { get; init; } = [];

    public bool AutoCompactInput { get; init; }

    public int DefaultCompactThreshold { get; init; } = 50_000;
}
