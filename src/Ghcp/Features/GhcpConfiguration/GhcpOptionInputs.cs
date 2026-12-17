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
}
