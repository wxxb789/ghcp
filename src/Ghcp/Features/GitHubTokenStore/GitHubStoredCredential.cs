namespace Ghcp.Features.GitHubTokenStore;

public sealed record GitHubStoredCredential(
    string AccountName,
    string GitHubToken,
    string? GheDomain)
{
    public override string ToString() =>
        GheDomain is null
            ? $"GitHubStoredCredential({AccountName})"
            : $"GitHubStoredCredential({AccountName}, gheDomain={GheDomain})";
}
