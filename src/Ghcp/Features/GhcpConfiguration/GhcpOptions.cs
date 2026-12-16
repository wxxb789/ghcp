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

    public required GhcpConfigFile File { get; init; }
}
