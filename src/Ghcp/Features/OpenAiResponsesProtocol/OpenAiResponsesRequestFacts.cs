using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.OpenAiResponsesProtocol;

/// <summary>
/// Facts extracted from one validated Responses document: marker scan results, item-policy
/// survivors, tool-normalization counts, legacy deprecated-field presence and shaping flags.
/// </summary>
public sealed class OpenAiResponsesRequestFacts
{
    private static readonly IReadOnlySet<string> EmptyKeys = new HashSet<string>(StringComparer.Ordinal);

    public ReadOnlyMemory<byte> Body { get; init; }

    internal JsonRewriteNode Root { get; init; } = null!;

    public string Model { get; init; } = string.Empty;

    public bool HadBom { get; init; }

    public bool InputTokensMode { get; init; }

    public bool UseFunctionApplyPatch { get; init; }

    public RequestFacts GenericFacts { get; init; } = new();

    public SubagentMarkerPayload? Marker { get; init; }

    public bool StreamTrue { get; init; }

    internal bool HasTools { get; init; }

    internal bool ParallelToolCalls { get; init; }

    internal bool FallbackVision { get; init; }

    internal bool ReasoningEffortRequested { get; init; }

    internal bool StructuredOutputRequested { get; init; }

    internal bool JsonObjectFormat { get; init; }

    public bool StreamNull { get; init; }

    public bool StoreChanged { get; init; }

    public bool InstructionsEmptied { get; init; }

    public bool InputStringEmptied { get; init; }

    public int InputItemFilteredCount { get; init; }

    public bool RemoteImageHit { get; init; }

    public bool HasAgentInitiator { get; init; }

    public bool Vision { get; init; }

    public int PhaseCount { get; init; }

    public int PhaseCountAfterCompaction { get; init; }

    public int CompactionRemovedCount { get; init; }

    public IReadOnlySet<string> RootKeys { get; init; } = EmptyKeys;

    public bool ContextManagementPresent { get; init; }

    public bool TemperaturePresent { get; init; }

    public bool TopPPresent { get; init; }

    public double? MaxOutputTokens { get; init; }

    public string? ReasoningEffort { get; init; }

    public int ApplyPatchCount { get; init; }

    public int FunctionSchemaNormalizedCount { get; init; }

    public bool GenerateSummaryPresent { get; init; }

    public bool SummaryNonNull { get; init; }

    public bool PromptCacheRetentionPresent { get; init; }

    public bool PromptPropertyPresent { get; init; }

    public bool PromptNonNull { get; init; }

    public int McpConnectorIndex { get; init; } = -1;
}
