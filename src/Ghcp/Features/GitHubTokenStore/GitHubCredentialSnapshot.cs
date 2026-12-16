namespace Ghcp.Features.GitHubTokenStore;

public sealed record GitHubCredentialSnapshot(
    string ActiveAccount,
    IReadOnlyDictionary<string, GitHubStoredCredential> Accounts)
{
    public override string ToString() =>
        $"GitHubCredentialSnapshot(active={ActiveAccount}, count={Accounts.Count})";
}
