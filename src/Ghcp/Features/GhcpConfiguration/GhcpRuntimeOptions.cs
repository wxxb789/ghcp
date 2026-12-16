namespace Ghcp.Features.GhcpConfiguration;

public sealed class GhcpRuntimeOptions
{
    public const string DefaultHost = "127.0.0.1";

    public const int DefaultPort = 4141;

    public string Host { get; init; } = DefaultHost;

    public int Port { get; init; } = DefaultPort;

    public required string GitHubToken { get; init; }

    public required Uri GitHubApiBaseUrl { get; init; }

    public Func<HttpMessageHandler>? PrimaryHandlerFactory { get; init; }

    public override string ToString() => $"GhcpRuntimeOptions({Host}:{Port})";
}
