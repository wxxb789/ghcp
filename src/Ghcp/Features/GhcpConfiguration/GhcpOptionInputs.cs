namespace Ghcp.Features.GhcpConfiguration;

/// <summary>The command-line values of one invocation, before any source is merged.</summary>
public sealed record GhcpOptionInputs
{
    public string? Host { get; init; }

    public string? Port { get; init; }

    public string? AccountType { get; init; }

    public bool Verbose { get; init; }

    public bool ProxyEnv { get; init; }

    public string? GitHubApiBaseUrl { get; init; }

    public string? GitHubBaseUrl { get; init; }

    public string? UpstreamQueueConcurrency { get; init; }

    public string? UpstreamQueueMaxRetries { get; init; }

    public string? UpstreamRecoveryBudgetSeconds { get; init; }

    public string? UpstreamQueueBaseDelaySeconds { get; init; }

    public string? UpstreamQueueMaxDelaySeconds { get; init; }

    public string? UpstreamTimeoutSeconds { get; init; }

    public string? IdleTimeoutSeconds { get; init; }

    public string? RateLimitSeconds { get; init; }

    public bool Wait { get; init; }

    public bool Manual { get; init; }

    public bool DumpFailedPayloads { get; init; }
}
