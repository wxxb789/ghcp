namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>ghc-proxy `context-management.ts` compaction threshold and injected JSON shape.</summary>
public static class ResponsesContextManagement
{
    public const int DefaultCompactThreshold = 50_000;

    public const double ThresholdRatio = 0.9;

    public static bool TryInject(
        bool enabled,
        IReadOnlyList<string> models,
        string resolvedModelId,
        double? maxPromptTokens,
        bool rootHasContextManagement,
        out string json)
    {
        ArgumentNullException.ThrowIfNull(models);
        ArgumentNullException.ThrowIfNull(resolvedModelId);

        json = string.Empty;
        if (!enabled
            || rootHasContextManagement
            || !models.Contains(resolvedModelId, StringComparer.Ordinal))
        {
            return false;
        }

        long threshold = maxPromptTokens is > 0
            ? (long)Math.Floor(maxPromptTokens.Value * ThresholdRatio)
            : DefaultCompactThreshold;
        json = $"[{{\"type\":\"compaction\",\"compact_threshold\":{threshold}}}]";
        return true;
    }
}
