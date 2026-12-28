using Ghcp.Kernel.Wire;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>The validated `config.json` values. An absent key is null; invalid keys are absent.</summary>
public sealed class GhcpConfigFile
{
    private static readonly IReadOnlyDictionary<string, string> EmptyEfforts =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public static GhcpConfigFile Empty { get; } = new();

    public IReadOnlyList<string> PresentKeys { get; init; } = Array.Empty<string>();

    public ModelFallbackConfig? ModelFallback { get; init; }

    public string? SmallModel { get; init; }

    public string? EffectiveSmallModel => string.IsNullOrWhiteSpace(SmallModel) ? null : SmallModel!.Trim();

    public bool? CompactUseSmallModel { get; init; }

    public bool EffectiveCompactUseSmallModel => CompactUseSmallModel ?? false;

    public bool? UseFunctionApplyPatch { get; init; }

    /// <summary>ghc-proxy's default is on: absent config enables the apply_patch shim.</summary>
    public bool EffectiveUseFunctionApplyPatch => UseFunctionApplyPatch ?? true;

    public bool? ResponsesApiAutoCompactInput { get; init; }

    public bool EffectiveResponsesApiAutoCompactInput => ResponsesApiAutoCompactInput ?? false;

    public bool? ResponsesApiAutoContextManagement { get; init; }

    public bool EffectiveResponsesApiAutoContextManagement => ResponsesApiAutoContextManagement ?? false;

    public IReadOnlyList<string>? ResponsesApiContextManagementModels { get; init; }

    public IReadOnlyList<string> EffectiveResponsesApiContextManagementModels =>
        ResponsesApiContextManagementModels ?? Array.Empty<string>();

    public IReadOnlyList<ResponsesApiParameterFilter>? ResponsesApiParameterFilters { get; init; }

    public IReadOnlyList<ResponsesApiParameterFilter> EffectiveResponsesApiParameterFilters =>
        ResponsesApiParameterFilters ?? Array.Empty<ResponsesApiParameterFilter>();

    public bool? ResponsesApiParameterFiltersReplaceDefault { get; init; }

    public bool EffectiveResponsesApiParameterFiltersReplaceDefault =>
        ResponsesApiParameterFiltersReplaceDefault ?? false;

    public IReadOnlyList<string>? ChatCompletionsUseMaxCompletionTokens { get; init; }

    public bool? ResponsesOfficialEmulator { get; init; }

    public bool EffectiveResponsesOfficialEmulator => ResponsesOfficialEmulator ?? false;

    public bool? ResponsesChatCompletionsFallback { get; init; }

    /// <summary>ghc-proxy parity: the Responses -> Chat bridge is opt-in and off by default.</summary>
    public bool EffectiveResponsesChatCompletionsFallback => ResponsesChatCompletionsFallback ?? false;

    public bool? CrossWireReach { get; init; }

    /// <summary>The three cross-wire cells are on by default; false restores pre-0010b selection.</summary>
    public bool EffectiveCrossWireReach => CrossWireReach ?? true;

    public bool? AcceptToolReference { get; init; }

    public bool EffectiveAcceptToolReference => AcceptToolReference ?? false;

    public int? ResponsesOfficialEmulatorTtlSeconds { get; init; }

    public int EffectiveResponsesOfficialEmulatorTtlSeconds => ResponsesOfficialEmulatorTtlSeconds ?? 14400;

    public IReadOnlyDictionary<string, string>? ModelReasoningEfforts { get; init; }

    public IReadOnlyDictionary<string, string> EffectiveModelReasoningEfforts =>
        ModelReasoningEfforts ?? EmptyEfforts;

    public IReadOnlyList<ModelRewrite>? ModelRewrites { get; init; }

    public IReadOnlyList<ModelRewrite> EffectiveModelRewrites => ModelRewrites ?? Array.Empty<ModelRewrite>();

    public long? UpstreamQueueConcurrency { get; init; }

    public int? UpstreamQueueMaxRetries { get; init; }

    public int? UpstreamRecoveryBudgetSeconds { get; init; }

    public OverloadFallbackMap? OverloadFallbacks { get; init; }

    public long? UpstreamQueueBaseDelaySeconds { get; init; }

    public long? UpstreamQueueMaxDelaySeconds { get; init; }

    public string? GheDomain { get; init; }

    public M365Config? M365 { get; init; }

    public AccountRoutingConfig? AccountRouting { get; init; }

    public string? GitHubApiBaseUrl { get; init; }

    public string? GitHubBaseUrl { get; init; }

    public string? ExtraCaCertsPath { get; init; }

    public string? EditorVersionUrl { get; init; }

    public bool? EditorVersionLocalProbe { get; init; }
}
