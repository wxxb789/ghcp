using Ghcp.Kernel.Wire;

namespace Ghcp.Features.GhcpConfiguration;

/// <summary>The one immutable resolution of CLI, environment and config.json for a command.</summary>
public sealed class GhcpOptions
{
    public required Sourced<string> Host { get; init; }

    public required Sourced<int> Port { get; init; }

    public required Sourced<string> AccountType { get; init; }

    public required Sourced<bool> Verbose { get; init; }

    public required Sourced<UpstreamProxyMode> UpstreamProxyMode { get; init; }

    public required Sourced<Uri> GitHubApiBaseUrl { get; init; }

    public required Sourced<Uri> GitHubBaseUrl { get; init; }

    public Sourced<string?> ExtraCaCertsPath { get; init; }

    public string ExtraCaCertsPathLabel => ExtraCaCertsPath.Source == GhcpOptionSource.Environment
        ? GhcpEnvironment.ExtraCaCerts
        : "config.json extraCaCertsPath";

    public required Sourced<string> EditorVersionUrl { get; init; }

    public required Sourced<bool> EditorVersionLocalProbe { get; init; }

    public required ModelFallbackSelection ModelFallback { get; init; }

    public Sourced<long> UpstreamQueueConcurrency { get; init; } = new(GhcpRuntimeOptions.DefaultUpstreamQueueConcurrency, GhcpOptionSource.Default);

    public Sourced<int> UpstreamQueueMaxRetries { get; init; } = new(GhcpRuntimeOptions.DefaultUpstreamQueueMaxRetries, GhcpOptionSource.Default);

    public Sourced<int> UpstreamRecoveryBudgetSeconds { get; init; } = new(GhcpRuntimeOptions.DefaultUpstreamRecoveryBudgetSeconds, GhcpOptionSource.Default);

    public Sourced<long> UpstreamQueueBaseDelaySeconds { get; init; } = new(GhcpRuntimeOptions.DefaultUpstreamQueueBaseDelaySeconds, GhcpOptionSource.Default);

    public Sourced<long> UpstreamQueueMaxDelaySeconds { get; init; } = new(GhcpRuntimeOptions.DefaultUpstreamQueueMaxDelaySeconds, GhcpOptionSource.Default);

    public Sourced<long> UpstreamTimeoutSeconds { get; init; } = new(GhcpRuntimeOptions.DefaultUpstreamTimeoutSeconds, GhcpOptionSource.Default);

    public Sourced<int?> IdleTimeoutSeconds { get; init; } = new(GhcpRuntimeOptions.DefaultIdleTimeoutSeconds, GhcpOptionSource.Default);

    public Sourced<long> RateLimitSeconds { get; init; }

    public Sourced<bool> Wait { get; init; }

    public Sourced<bool> Manual { get; init; }

    public Sourced<bool> DumpFailedPayloads { get; init; } = new(false, GhcpOptionSource.Default);

    public OverloadFallbackMap OverloadFallbacks => File.OverloadFallbacks ?? OverloadFallbackMap.Empty;

    public required GhcpConfigFile File { get; init; }
}
