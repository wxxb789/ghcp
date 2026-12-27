using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.GitHubTokenStore;
using Ghcp.Platform;
using TokenStore = Ghcp.Features.GitHubTokenStore.GitHubTokenStore;

namespace Ghcp.Features.AccountRegistry;

/// <summary>
/// Crash-safe account-routing persistence (ghc-proxy <c>src/accounts/manager.ts</c> and
/// <c>src/accounts/persistence.ts</c>). Goal 0013b ships the startup migration bootstrap path;
/// dashboard add/remove/default mutations and in-journal publication are Goal 0016's.
/// </summary>
public sealed class AccountRegistry
{
    public const string EnableRoutingFailureMessage = "Could not enable named-account routing.";

    public const string RoutingConflictMessage =
        "config.json accountRouting was changed by another ghcp process in a way that conflicts with this change. Restart ghcp to load the saved routing, then try again.";

    public const string RollbackFailureMessage =
        "Account management update failed and could not be rolled back. Restart ghcp to recover the transaction journal before retrying.";

    private readonly AccountManagementPaths _paths;
    private readonly AccountManagementTransaction _transaction;
    private readonly ConfigFileStore _configStore;
    private readonly TokenStore _tokenStore;
    private readonly Action<string>? _warn;
    private readonly Dictionary<string, AccountRuntime> _runtimes;
    private CompiledAccountRouting _routing;
    private bool _routingEnabled;

    public AccountRegistry(
        CompiledAccountRouting routing,
        bool routingEnabled,
        IEnumerable<AccountRuntime> runtimes,
        AccountManagementPaths paths,
        IOwnerOnlyFileStore fileStore,
        IProcessLiveness processLiveness,
        ConfigFileStore configStore,
        TokenStore tokenStore,
        Action<string>? warn = null)
    {
        ArgumentNullException.ThrowIfNull(routing);
        ArgumentNullException.ThrowIfNull(runtimes);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(fileStore);
        ArgumentNullException.ThrowIfNull(processLiveness);
        ArgumentNullException.ThrowIfNull(configStore);
        ArgumentNullException.ThrowIfNull(tokenStore);

        _routing = routing;
        _routingEnabled = routingEnabled;
        _paths = paths;
        _runtimes = runtimes.ToDictionary(runtime => runtime.Name, StringComparer.Ordinal);
        _transaction = new AccountManagementTransaction(fileStore, processLiveness);
        _configStore = configStore;
        _tokenStore = tokenStore;
        _warn = warn;
        AssertManagedRoutingInvariant();
    }

    public AccountRoutingSummary GetRoutingSummary() =>
        new(_routing.BaseHostname, _routing.DefaultAccount, _routingEnabled);

    /// <summary>
    /// Read-only snapshot of the attached account routing and runtimes sorted by account name with
    /// invariant culture (ghc-proxy localeCompare), for dashboard target views and account routes.
    /// </summary>
    public AccountSnapshot GetSnapshot()
    {
        var hostnameByAccount = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string hostname, string account) in _routing.Hostnames)
        {
            hostnameByAccount[account] = hostname;
        }

        List<AccountSnapshotEntry> accounts = _runtimes.Values
            .Where(runtime => hostnameByAccount.ContainsKey(runtime.Name))
            .OrderBy(runtime => runtime.Name, StringComparer.InvariantCulture)
            .Select(runtime => new AccountSnapshotEntry(
                runtime.Name,
                hostnameByAccount[runtime.Name],
                string.Equals(runtime.Name, _routing.DefaultAccount, StringComparison.Ordinal),
                runtime))
            .ToList();
        return new AccountSnapshot(GetRoutingSummary(), accounts);
    }

    /// <summary>
    /// Startup migration bootstrap: persists <paramref name="hostname"/> as the default account's
    /// dedicated hostname inside a journal, then enables routing and installs the routed table.
    /// </summary>
    public async Task<CompiledAccountRouting> BootstrapRoutingAsync(
        string hostname,
        AccountRuntimeTable table,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(table);

        string normalized = DnsHostname.Normalize(hostname);
        var nextConfig = new AccountRoutingConfig(
            _routing.BaseHostname,
            _routing.DefaultAccount,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [normalized] = _routing.DefaultAccount,
            });
        List<string> knownAccounts = _runtimes.Keys
            .Where(name => !string.Equals(name, AccountRoutingCompiler.ReservedM365Target, StringComparison.Ordinal))
            .ToList();
        CompiledAccountRouting nextRouting = AccountRoutingCompiler.Compile(nextConfig, knownAccounts);

        await PersistRoutingOrFailAsync(new AccountRoutingUpdate(nextConfig), cancellationToken);
        _routing = nextRouting;
        _routingEnabled = true;
        AssertManagedRoutingInvariant();
        table.Configure(_routing, _runtimes.Values);
        return _routing;
    }

    private async Task PersistRoutingOrFailAsync(AccountRoutingUpdate update, CancellationToken cancellationToken)
    {
        try
        {
            await RunPersistedAccountMutationAsync(
                () => WriteAccountRoutingAsync(update, cancellationToken),
                cancellationToken);
        }
        catch (AccountManagementException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new AccountManagementException(EnableRoutingFailureMessage, 500, ex);
        }
    }

    private async Task RunPersistedAccountMutationAsync(Func<Task> mutation, CancellationToken cancellationToken)
    {
        GhcpConfigFile previousSnapshot = _configStore.Current;
        await _transaction.BeginAsync(_paths, cancellationToken);
        try
        {
            await mutation();
            await _transaction.CommitAsync(_paths, cancellationToken);
        }
        catch (Exception error)
        {
            try
            {
                await _transaction.RollbackAsync(_paths, cancellationToken);
                _configStore.RestoreSnapshot(previousSnapshot);
            }
            catch (Exception rollbackError)
            {
                throw new AccountManagementException(RollbackFailureMessage, 500, rollbackError);
            }

            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            throw;
        }
    }

    private async Task WriteAccountRoutingAsync(AccountRoutingUpdate update, CancellationToken cancellationToken)
    {
        GitHubCredentialSnapshot? snapshot = await _tokenStore.ReadAsync(_paths.CredentialsPath, _warn, cancellationToken);
        List<string> accountNames = snapshot is null ? [] : [.. snapshot.Accounts.Keys];

        await _configStore.UpdateFieldAsync(
            "accountRouting",
            stored =>
            {
                try
                {
                    AccountRoutingConfig? storedConfig = stored is { } element
                        ? AccountRoutingSchema.Parse(element)
                        : null;
                    AccountRoutingConfig rebased = RebaseAccountRoutingUpdate(storedConfig, update);
                    AccountRoutingCompiler.Compile(rebased, accountNames);
                    return ToJson(rebased);
                }
                catch (Exception ex)
                {
                    throw new AccountManagementException(RoutingConflictMessage, 409, ex);
                }
            },
            failOnReadError: true,
            cancellationToken);
    }

    private static AccountRoutingConfig RebaseAccountRoutingUpdate(
        AccountRoutingConfig? stored,
        AccountRoutingUpdate update)
    {
        AccountRoutingConfig next = update.Next;
        if (stored is null)
        {
            return next;
        }

        AccountRoutingConfig previous = update.Previous
            ?? new AccountRoutingConfig(next.BaseHostname, next.DefaultAccount, new Dictionary<string, string>(StringComparer.Ordinal));
        var hostnames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string hostname, string target) in stored.Hostnames)
        {
            hostnames[hostname] = target;
        }

        var touched = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string hostname in previous.Hostnames.Keys)
        {
            if (seen.Add(hostname))
            {
                touched.Add(hostname);
            }
        }

        foreach (string hostname in next.Hostnames.Keys)
        {
            if (seen.Add(hostname))
            {
                touched.Add(hostname);
            }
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

    private static JsonObject ToJson(AccountRoutingConfig config)
    {
        var hostnames = new JsonObject();
        foreach ((string hostname, string account) in config.Hostnames)
        {
            hostnames[hostname] = account;
        }

        return new JsonObject
        {
            ["baseHostname"] = config.BaseHostname,
            ["defaultAccount"] = config.DefaultAccount,
            ["hostnames"] = hostnames,
        };
    }

    private void AssertManagedRoutingInvariant()
    {
        var dedicated = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string hostname, string accountName) in _routing.Hostnames)
        {
            if (!dedicated.TryAdd(accountName, hostname))
            {
                throw new InvalidOperationException(
                    $"Dashboard account management requires exactly one dedicated hostname for account {AccountRoutingCompiler.Quote(accountName)}.");
            }
        }

        foreach (string accountName in _runtimes.Keys)
        {
            if (!dedicated.ContainsKey(accountName))
            {
                throw new InvalidOperationException(
                    $"Dashboard account management requires exactly one dedicated hostname for account {AccountRoutingCompiler.Quote(accountName)}.");
            }
        }
    }
}
