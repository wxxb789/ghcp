namespace Ghcp.Features.AuthCommand;

public sealed record AuthCommandOptions(
    string? Account,
    bool ShowToken,
    bool OpenBrowser,
    string? GitHubBaseUrl,
    string? GitHubApiBaseUrl,
    bool Verbose = false,
    string? GheDomain = null);
