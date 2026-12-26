using System.Text;
using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.Features.AccountRouting;

/// <summary>
/// Ports ghc-proxy's <c>compileAccountRouting</c> and <c>resolveAccountName</c>
/// (<c>src/lib/account-routing.ts:169-255</c>) with the ASCII-only hostname fallback
/// (delta <c>routing-idna-ascii</c>).
/// </summary>
public static class AccountRoutingCompiler
{
    public const string ReservedM365Target = "m365";

    private const string LoopbackDefaultHostname = "127.0.0.1";

    public static CompiledAccountRouting Compile(AccountRoutingConfig config, IEnumerable<string> accountNames)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(accountNames);

        string baseHostname = NormalizeHostname(config.BaseHostname);
        string defaultAccount = NormalizeAccount(config.DefaultAccount);
        var hostnames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string rawHostname, string rawAccount) in config.Hostnames)
        {
            string hostname = NormalizeHostname(rawHostname);
            if (string.Equals(hostname, baseHostname, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"accountRouting.hostnames must not repeat the base hostname {Quote(baseHostname)}.");
            }

            if (hostnames.ContainsKey(hostname))
            {
                throw new InvalidOperationException(
                    $"accountRouting.hostnames contains multiple entries for the same DNS hostname {Quote(hostname)}.");
            }

            hostnames[hostname] = NormalizeAccount(rawAccount);
        }

        var knownAccounts = new HashSet<string>(accountNames, StringComparer.Ordinal);
        if (knownAccounts.Contains(ReservedM365Target))
        {
            throw new InvalidOperationException(
                $"The target name {Quote(ReservedM365Target)} is reserved for the Microsoft 365 gateway and may not be used by a GitHub account.");
        }

        var knownTargets = new HashSet<string>(knownAccounts, StringComparer.Ordinal) { ReservedM365Target };
        if (!knownTargets.Contains(defaultAccount))
        {
            throw new InvalidOperationException(
                $"accountRouting selects missing default account {Quote(defaultAccount)}.");
        }

        foreach ((string hostname, string accountName) in hostnames)
        {
            if (!knownTargets.Contains(accountName))
            {
                throw new InvalidOperationException(
                    $"accountRouting hostname {Quote(hostname)} selects missing account {Quote(accountName)}.");
            }
        }

        var dedicatedCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string accountName in hostnames.Values)
        {
            dedicatedCounts[accountName] = dedicatedCounts.GetValueOrDefault(accountName) + 1;
        }

        var routedAccounts = new List<string> { defaultAccount };
        var seen = new HashSet<string>(StringComparer.Ordinal) { defaultAccount };
        foreach (string accountName in hostnames.Values)
        {
            if (seen.Add(accountName))
            {
                routedAccounts.Add(accountName);
            }
        }

        foreach (string accountName in routedAccounts)
        {
            if (dedicatedCounts.GetValueOrDefault(accountName) != 1)
            {
                throw new InvalidOperationException(
                    $"accountRouting requires exactly one dedicated hostname for account {Quote(accountName)}.");
            }
        }

        var kinds = new Dictionary<string, AccountTargetKind>(StringComparer.Ordinal);
        foreach (string target in routedAccounts)
        {
            kinds[target] = string.Equals(target, ReservedM365Target, StringComparison.Ordinal)
                ? AccountTargetKind.M365
                : AccountTargetKind.Github;
        }

        return new CompiledAccountRouting(baseHostname, defaultAccount, hostnames, kinds);
    }

    public static string? ResolveAccountName(CompiledAccountRouting routing, string requestHostname)
    {
        ArgumentNullException.ThrowIfNull(routing);
        ArgumentNullException.ThrowIfNull(requestHostname);

        if (string.Equals(requestHostname, LoopbackDefaultHostname, StringComparison.Ordinal))
        {
            return routing.DefaultAccount;
        }

        if (!DnsHostname.TryNormalize(requestHostname, out string hostname, out _))
        {
            return null;
        }

        if (string.Equals(hostname, routing.BaseHostname, StringComparison.Ordinal))
        {
            return routing.DefaultAccount;
        }

        return routing.Hostnames.TryGetValue(hostname, out string? accountName) ? accountName : null;
    }

    private static string NormalizeHostname(string value)
    {
        try
        {
            return DnsHostname.Normalize(value);
        }
        catch (ConfigFieldException ex)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }
    }

    private static string NormalizeAccount(string value)
    {
        if (!AccountRoutingName.TryNormalize(value, out string normalized, out string? error))
        {
            throw new InvalidOperationException(error);
        }

        return normalized;
    }

    /// <summary>JavaScript <c>JSON.stringify</c> quoting for one string, AOT-safe (no reflection).</summary>
    internal static string Quote(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                default:
                    if (c < 0x20)
                    {
                        builder.Append("\\u").Append(((int)c).ToString("x4"));
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }
}
