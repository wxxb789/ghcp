namespace Ghcp.Features.StartCommand;

public sealed record StartCommandOptions(
    string Host,
    int Port,
    string? GitHubToken,
    string? GitHubApiBaseUrl)
{
    public override string ToString() => $"StartCommandOptions({Host}:{Port})";
}
