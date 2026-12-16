namespace Ghcp.Features.GhcpConfiguration;

public sealed class GhcpRuntimeOptions
{
    public string Host { get; init; } = "127.0.0.1";

    public int Port { get; init; } = 4141;

    public required string GitHubToken { get; init; }

    public required Uri GitHubApiBaseUrl { get; init; }

    public Func<HttpMessageHandler>? CopilotPrimaryHandler { get; init; }

    public override string ToString() => $"GhcpRuntimeOptions({Host}:{Port})";
}
