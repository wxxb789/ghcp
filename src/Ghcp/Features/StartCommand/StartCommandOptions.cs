namespace Ghcp.Features.StartCommand;

public sealed record StartCommandOptions(
    string Host,
    int Port,
    string? GitHubToken,
    string? GitHubApiBaseUrl,
    string? GitHubBaseUrl = null,
    string? AccountType = null,
    bool ShowToken = false,
    bool OpenBrowser = false)
{
    public override string ToString() => $"StartCommandOptions({Host}:{Port})";
}
