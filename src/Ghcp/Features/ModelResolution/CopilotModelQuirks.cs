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

    public static IReadOnlyList<string> ReasoningEffort(CopilotModel? model) =>
        model?.Capabilities?.Supports?.ReasoningEffort ?? [];

    private static string GetModelId(CopilotModel model) =>
        model.Id.ValueKind == System.Text.Json.JsonValueKind.String
            ? model.Id.GetString() ?? string.Empty
            : string.Empty;
}
