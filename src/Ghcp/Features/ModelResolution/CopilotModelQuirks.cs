using Ghcp.Features.ModelCatalog;

namespace Ghcp.Features.ModelResolution;

/// <summary>
/// Dated, id-scoped model behavior lists from ghc-proxy `state/model-cache.ts:12-42,131-155`.
/// </summary>
public static class CopilotModelQuirks
{
    // Probed 2026-03-14 (ghc-proxy model-cache.ts:12-21): these models reject `output_config` on native
    // Messages with "Extra inputs are not permitted". Time-bounded ID list.
    public static IReadOnlySet<string> RejectingOutputConfig { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "claude-sonnet-4.5",
        "claude-haiku-4.5",
    };

    // Probed 2026-07-26 (ghc-proxy model-cache.ts:23-42): these models advertise structured_outputs but
    // a Vertex organization policy blocks it on native Messages. Account-scoped and time-bounded.
    public static IReadOnlySet<string> BlockingNativeStructuredOutput { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "claude-opus-4.7",
        "claude-sonnet-4.6",
    };

    public static bool SupportsOutputConfig(CopilotModel? model)
    {
        if (model is null)
        {
            return true;
        }

        return !RejectingOutputConfig.Contains(GetModelId(model));
    }

    public static bool SupportsStructuredOutputs(CopilotModel? model)
    {
        if (model is null)
        {
            return false;
        }

        if (BlockingNativeStructuredOutput.Contains(GetModelId(model)))
        {
            return false;
        }

        return model.Capabilities?.Supports?.StructuredOutputs ?? false;
    }

    public static bool SupportsAdaptiveThinking(CopilotModel? model) =>
        model?.Capabilities?.Supports?.AdaptiveThinking ?? false;

    /// <summary>The model advertises an image endpoint and no text endpoint.</summary>
    public static bool IsImageOnly(CopilotModel? model) =>
        model?.SupportedEndpoints is { } endpoints
        && (endpoints.Contains("/v1/images/generations", StringComparer.Ordinal)
            || endpoints.Contains("/v1/images/edits", StringComparer.Ordinal))
        && !endpoints.Contains("/chat/completions", StringComparer.Ordinal)
        && !endpoints.Contains("/v1/messages", StringComparer.Ordinal)
        && !endpoints.Contains("/responses", StringComparer.Ordinal);

    public static IReadOnlyList<string> ReasoningEffort(CopilotModel? model) =>
        model?.Capabilities?.Supports?.ReasoningEffort ?? [];

    // Probed 2026-08-04 (ghc-proxy parameter-filter.ts:281-284,
    // docs/research/grok-4.5-schema.md): grok-4.5 rejects `reasoning.effort: "none"` even
    // though it advertises ['low','medium','high'] and accepts `minimal` unadvertised.
    public static IReadOnlyDictionary<string, IReadOnlySet<string>> RejectedUnrankedEfforts { get; } =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["grok-4.5"] = new HashSet<string>(StringComparer.Ordinal) { "none" },
        };

    public static bool RejectsUnrankedEffort(string? modelId, string effort) =>
        modelId is not null
        && RejectedUnrankedEfforts.TryGetValue(modelId, out IReadOnlySet<string>? rejected)
        && rejected.Contains(effort);

    private static string GetModelId(CopilotModel model) =>
        model.Id.ValueKind == System.Text.Json.JsonValueKind.String
            ? model.Id.GetString() ?? string.Empty
            : string.Empty;
}
