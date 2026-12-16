namespace Ghcp.Features.StartCommand;

public sealed record StartCommandOptions(
    string? Host,
    string? Port,
    string? GitHubToken,
    string? GitHubApiBaseUrl,
    string? GitHubBaseUrl = null,
    string? AccountType = null,
    bool ShowToken = false,
    bool OpenBrowser = false,
    bool Verbose = false,
    bool ProxyEnv = false)
{
    public TimeSpan? ShutdownTimeout { get; init; }

    public Action<SocketsHttpHandler>? ConfigureSocketsHandler { get; init; }

    public override string ToString() => $"StartCommandOptions({Host ?? "?"}:{Port ?? "?"})";
}
