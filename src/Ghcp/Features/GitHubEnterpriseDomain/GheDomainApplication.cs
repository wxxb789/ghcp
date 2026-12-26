namespace Ghcp.Features.GitHubEnterpriseDomain;

/// <summary>
/// Applies the effective GHE domain and promotes <c>individual</c> to <c>enterprise</c>
/// (<c>src/clients/ghe-domain.ts:59-73</c>). A null override leaves the configured value alone;
/// an empty string clears it.
/// </summary>
public static class GheDomainApplication
{
    public static void Apply(GheDomainTarget target, string? configuredDomain, string? overrideDomain = null)
    {
        ArgumentNullException.ThrowIfNull(target);

        target.GheDomain = configuredDomain;
        if (overrideDomain is not null)
        {
            target.GheDomain = overrideDomain.Length == 0
                ? null
                : GheDomainNormalizer.Normalize(overrideDomain);
        }

        if (!string.IsNullOrEmpty(target.GheDomain) && target.AccountType == GheAccountType.Individual)
        {
            target.AccountType = GheAccountType.Enterprise;
        }
    }
}
