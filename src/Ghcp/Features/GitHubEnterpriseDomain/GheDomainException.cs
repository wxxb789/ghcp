namespace Ghcp.Features.GitHubEnterpriseDomain;

public sealed class GheDomainException : Exception
{
    public GheDomainException(string message)
        : base(message)
    {
    }
}
