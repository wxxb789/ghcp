using Ghcp.Platform;

namespace Ghcp.Features.M365BrokerCredential;

internal static class M365AccountSelection
{
    internal static IReadOnlyList<M365BrokerAccount> Deduplicate(IReadOnlyList<M365BrokerAccount> accounts) =>
        accounts.DistinctBy(account => account.HomeAccountId, StringComparer.Ordinal).ToArray();

    internal static M365BrokerAccount? Select(IReadOnlyList<M365BrokerAccount> accounts, M365BrokerOptions options)
    {
        if (options.Selector is { } selector)
        {
            return Unique(accounts.Where(account =>
                string.Equals(account.Username, selector, StringComparison.OrdinalIgnoreCase) ||
                (!options.UsernameOnly && string.Equals(account.HomeAccountId, selector, StringComparison.Ordinal))));
        }

        return Unique(accounts.Where(account => account.HomeAccountId.EndsWith(
            "." + M365BrokerParameters.Tenant, StringComparison.OrdinalIgnoreCase))) ?? Unique(accounts);
    }

    private static M365BrokerAccount? Unique(IEnumerable<M365BrokerAccount> accounts)
    {
        using IEnumerator<M365BrokerAccount> enumerator = accounts.GetEnumerator();
        if (!enumerator.MoveNext())
        {
            return null;
        }

        M365BrokerAccount candidate = enumerator.Current;
        return enumerator.MoveNext() ? null : candidate;
    }
}
