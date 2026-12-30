using System.Net;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.GhcpConfiguration;

public sealed partial class GhcpRuntimeOptions
{
    public const string DefaultHost = "127.0.0.1";

    public const int DefaultPort = 4141;

    public const int DefaultUpstreamQueueConcurrency = 10;

    public const int DefaultUpstreamQueueMaxRetries = 1;

    public const int DefaultUpstreamRecoveryBudgetSeconds = 60;

    public const int DefaultUpstreamQueueBaseDelaySeconds = 2;

    public const int DefaultUpstreamQueueMaxDelaySeconds = 60;

    public const int DefaultUpstreamTimeoutSeconds = 1800;

    public const int DefaultIdleTimeoutSeconds = 120;

    private static readonly IReadOnlyDictionary<string, string> EmptyEfforts =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public string Host { get; init; } = DefaultHost;

    public int Port { get; init; } = DefaultPort;

    public required string GitHubToken { get; init; }

    public required Uri GitHubApiBaseUrl { get; init; }

    /// <summary>Explicit GitHub web base override (config/env/flag) for dashboard device auth; null uses the GHE/public default.</summary>
    public Uri? GitHubBaseUrlOverride { get; init; }

    /// <summary>Explicit GitHub API base override for dashboard device auth; null uses the GHE/public default.</summary>
    public Uri? GitHubApiBaseUrlOverride { get; init; }

    public string AccountType { get; init; } = "individual";

    public string? GheDomain { get; init; }

    /// <summary>Runtime name for the legacy single-account mode; the migrated account alias.</summary>
    public string? LegacyAccountName { get; init; }

    public bool ShowToken { get; init; }

    public bool Verbose { get; init; }

    /// <summary>
    /// The editor version. The startup probe runs concurrently with credential, host and account
    /// startup and publishes its result through <see cref="SetResolvedEditorVersion"/> as soon as it
    /// resolves; consumers read the value per request, so requests issued before the probe finished
    /// carry <see cref="CopilotHeaders.FallbackEditorVersion"/> and later ones the resolved version.
    /// </summary>
    public string EditorVersion
    {
        get => _editorVersion;
        init => _editorVersion = value;
    }

    private volatile string _editorVersion = CopilotHeaders.FallbackEditorVersion;

    /// <summary>Publishes the concurrently resolved probe result; safe to call from any thread.</summary>
    internal void SetResolvedEditorVersion(string version)
    {
        ArgumentException.ThrowIfNullOrEmpty(version);
        _editorVersion = version;
    }

    public IWebProxy? UpstreamProxy { get; init; }

    public UpstreamTrustAnchors? TrustAnchors { get; init; }

    public TimeSpan? ShutdownTimeout { get; init; }

    public Func<HttpMessageHandler>? PrimaryHandlerFactory { get; init; }

    public Action<SocketsHttpHandler>? ConfigureSocketsHandler { get; init; }

    public TimeProvider? TimeProvider { get; init; }

    public ModelFallbackSelection? ModelFallback { get; init; }

    public IReadOnlyList<ModelRewrite> ModelRewrites { get; init; } = Array.Empty<ModelRewrite>();

    public string? SmallModel { get; init; }

    public bool CompactUseSmallModel { get; init; }

    public bool UseFunctionApplyPatch { get; init; } = true;

    public bool ResponsesChatCompletionsFallback { get; init; }

    public bool ResponsesOfficialEmulator { get; init; }

    public int ResponsesOfficialEmulatorTtlSeconds { get; init; } = 14400;

    public bool CrossWireReach { get; init; } = true;

    public bool AcceptToolReference { get; init; }

    public IReadOnlyDictionary<string, string> ModelReasoningEfforts { get; init; } = EmptyEfforts;

    /// <summary>The resolved `m365` config block, for read-only dashboard projection in legacy starts.</summary>
    public M365Config? M365Config { get; init; }

    public bool ResponsesApiAutoCompactInput { get; init; }

    public bool ResponsesApiAutoContextManagement { get; init; }

    public IReadOnlyList<string> ResponsesApiContextManagementModels { get; init; } = Array.Empty<string>();

    public IReadOnlyList<ResponsesApiParameterFilter> ResponsesApiParameterFilters { get; init; } =
        Array.Empty<ResponsesApiParameterFilter>();

    public bool ResponsesApiParameterFiltersReplaceDefault { get; init; }

    public long UpstreamQueueConcurrency { get; init; } = DefaultUpstreamQueueConcurrency;

    public int UpstreamQueueMaxRetries { get; init; } = DefaultUpstreamQueueMaxRetries;

    public int UpstreamRecoveryBudgetSeconds { get; init; } = DefaultUpstreamRecoveryBudgetSeconds;

    public long UpstreamQueueBaseDelaySeconds { get; init; } = DefaultUpstreamQueueBaseDelaySeconds;

    public long UpstreamQueueMaxDelaySeconds { get; init; } = DefaultUpstreamQueueMaxDelaySeconds;

    public long UpstreamTimeoutSeconds { get; init; } = DefaultUpstreamTimeoutSeconds;

    public Func<double>? UpstreamJitter { get; init; }

    public OverloadFallbackMap OverloadFallbacks { get; init; } = OverloadFallbackMap.Empty;

    public int? IdleTimeoutSeconds { get; init; } = DefaultIdleTimeoutSeconds;

    public long RateLimitSeconds { get; init; }

    public bool Wait { get; init; }

    public bool Manual { get; init; }

    /// <summary>Write the shaped upstream /responses body to dumps/400-*.json on an upstream 400.</summary>
    public bool DumpFailedPayloads { get; init; }

    /// <summary>Opt-in loopback-only benchmark snapshot endpoint (performance.md M4).</summary>
    public bool RuntimeStats { get; init; }

    public TextWriter? ConsoleOut { get; init; }

    /// <summary>Diagnostics: warnings and startup messages the host chose to capture.</summary>
    public TextWriter? ConsoleError { get; init; }

    /// <summary>
    /// The approval prompt's writer. Null keeps the platform's fail-closed standard error, which is
    /// not the same stream as <see cref="ConsoleError"/>: a diagnostic writer may swallow a broken pipe.
    /// </summary>
    public TextWriter? ApprovalConsoleError { get; init; }

    public override string ToString() => $"GhcpRuntimeOptions({Host}:{Port})";
}
