using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.Features.AccountRouting;

/// <summary>
/// Applies only what <paramref name="update"/> changed to the routing stored now
/// (<c>src/lib/account-routing.ts:121-167</c>). Hostnames a change added, reassigned or removed are
/// applied, every stored hostname of a removed target is dropped, and base hostname/default account
/// follow only where the change changed them. A touched hostname another process bound to a third
/// target throws instead of being overwritten.
/// </summary>
public static class RebaseAccountRoutingUpdate
{
    public static AccountRoutingConfig Apply(AccountRoutingConfig? stored, AccountRoutingUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);
        AccountRoutingConfig next = update.Next;
        if (stored is null)
        {
            return next;
        }

        AccountRoutingConfig previous = update.Previous
            ?? new AccountRoutingConfig(
                next.BaseHostname,
                next.DefaultAccount,
                new Dictionary<string, string>(StringComparer.Ordinal));
        var nextTargets = new HashSet<string>(next.Hostnames.Values, StringComparer.Ordinal);
        var removedTargets = new HashSet<string>(
            previous.Hostnames.Values.Where(target => !nextTargets.Contains(target)),
            StringComparer.Ordinal);
        var hostnames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string hostname, string target) in stored.Hostnames)
        {
            if (!removedTargets.Contains(target))
            {
                hostnames[hostname] = target;
            }
        }

        var touched = new HashSet<string>(StringComparer.Ordinal);
        foreach (string hostname in previous.Hostnames.Keys)
        {
            touched.Add(hostname);
        }

        foreach (string hostname in next.Hostnames.Keys)
        {
            touched.Add(hostname);
        }

        foreach (string hostname in touched)
        {
            previous.Hostnames.TryGetValue(hostname, out string? before);
            next.Hostnames.TryGetValue(hostname, out string? after);
            if (string.Equals(before, after, StringComparison.Ordinal))
            {
                continue;
            }

            stored.Hostnames.TryGetValue(hostname, out string? current);
            if (!string.Equals(current, before, StringComparison.Ordinal)
                && !string.Equals(current, after, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"accountRouting hostname {AccountRoutingCompiler.Quote(hostname)} was changed by another process.");
            }

            if (after is null)
            {
                hostnames.Remove(hostname);
            }
            else
            {
                hostnames[hostname] = after;
            }
        }

        string baseHostname = string.Equals(next.BaseHostname, previous.BaseHostname, StringComparison.Ordinal)
            ? stored.BaseHostname
            : next.BaseHostname;
        string defaultAccount = string.Equals(next.DefaultAccount, previous.DefaultAccount, StringComparison.Ordinal)
            ? stored.DefaultAccount
            : next.DefaultAccount;
        return new AccountRoutingConfig(baseHostname, defaultAccount, hostnames);
    }
}
