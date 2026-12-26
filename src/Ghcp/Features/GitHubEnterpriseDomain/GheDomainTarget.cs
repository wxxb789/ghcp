namespace Ghcp.Features.GitHubEnterpriseDomain;

public sealed class GheDomainTarget
{
    public string? GheDomain { get; set; }

    public GheAccountType AccountType { get; set; } = GheAccountType.Individual;
}
