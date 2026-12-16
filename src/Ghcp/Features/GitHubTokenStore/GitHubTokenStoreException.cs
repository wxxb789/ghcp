namespace Ghcp.Features.GitHubTokenStore;

public sealed class GitHubTokenStoreException : Exception
{
    public GitHubTokenStoreException(string message)
        : base(message)
    {
    }

    public GitHubTokenStoreException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
