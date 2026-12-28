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
public sealed partial class AccountRegistry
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
    private readonly Action<CompiledAccountRouting, IReadOnlyCollection<AccountRuntime>>? _applyRuntime;
    private readonly Dictionary<string, Action> _refreshCleanups;
    private readonly Func<RoutedM365Settings, string?, bool, AccountRuntime>? _m365RuntimeFactory;
    private readonly string? _mscAuthAccount;
    private readonly HashSet<string> _knownAccountNames;
    private readonly HashSet<string> _reservedAccountNames = new(StringComparer.Ordinal);
    private readonly HashSet<string> _reservedHostnames = new(StringComparer.Ordinal);
    private readonly Lock _stateGate = new();
    private readonly Lock _reservationGate = new();
    private readonly Lock _mutationGate = new();
    private Dictionary<string, AccountRuntime> _runtimes;
    private CompiledAccountRouting _routing;
    private bool _routingEnabled;
    private Task _mutationTail = Task.CompletedTask;
    private volatile bool _stopped;

    public AccountRegistry(
        CompiledAccountRouting routing,
        bool routingEnabled,
        IEnumerable<AccountRuntime> runtimes,
        AccountManagementPaths paths,
        IOwnerOnlyFileStore fileStore,
        IProcessLiveness processLiveness,
        ConfigFileStore configStore,
        TokenStore tokenStore,
        Action<string>? warn = null,
        Action<CompiledAccountRouting, IReadOnlyCollection<AccountRuntime>>? applyRuntime = null,
        IReadOnlyDictionary<string, Action>? refreshCleanups = null,
        Func<RoutedM365Settings, string?, bool, AccountRuntime>? m365RuntimeFactory = null,
        string? mscAuthAccount = null)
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
        _applyRuntime = applyRuntime;
        _m365RuntimeFactory = m365RuntimeFactory;
        _mscAuthAccount = mscAuthAccount;
        _refreshCleanups = CreateRefreshCleanups(_runtimes.Values);
        if (refreshCleanups is not null)
        {
            foreach ((string accountName, Action cleanup) in refreshCleanups)
            {
                _refreshCleanups[accountName] = cleanup;
            }
        }
        _knownAccountNames = new HashSet<string>(
            _runtimes.Keys.Where(name => !string.Equals(name, AccountRoutingCompiler.ReservedM365Target, StringComparison.Ordinal)),
            StringComparer.Ordinal);
        AssertManagedRoutingInvariant();
    }

    internal static Dictionary<string, Action> CreateRefreshCleanups(IEnumerable<AccountRuntime> runtimes)
    {
        var cleanups = new Dictionary<string, Action>(StringComparer.Ordinal);
        foreach (AccountRuntime runtime in runtimes)
        {
            if (RefreshCleanupFor(runtime) is { } cleanup)
            {
                cleanups[runtime.Name] = cleanup;
            }
        }

        return cleanups;
    }

    internal static Action? RefreshCleanupFor(AccountRuntime runtime) =>
        runtime.Bearer is IAsyncDisposable disposable
            ? () => disposable.DisposeAsync().AsTask().GetAwaiter().GetResult()
            : null;

    public AccountRoutingSummary GetRoutingSummary()
    {
        lock (_stateGate)
        {
            return new(_routing.BaseHostname, _routing.DefaultAccount, _routingEnabled);
        }
    }

    public bool RoutingEnabled
    {
        get
        {
            lock (_stateGate)
            {
                return _routingEnabled;
            }
        }
    }

    public string BaseHostname
    {
        get
        {
            lock (_stateGate)
            {
                return _routing.BaseHostname;
            }
        }
    }

    /// <summary>
    /// Read-only snapshot of the attached account routing and runtimes sorted by account name with
    /// invariant culture (ghc-proxy localeCompare), for dashboard target views and account routes.
    /// </summary>
    public AccountSnapshot GetSnapshot()
    {
        lock (_stateGate)
        {
            var hostnameByAccount = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach ((string hostname, string account) in _routing.Hostnames)
            {
                hostnameByAccount[account] = hostname;
            }

            List<AccountSnapshotEntry> accounts = _runtimes.Values
                .OrderBy(runtime => runtime.Name, StringComparer.InvariantCulture)
                .Select(runtime => new AccountSnapshotEntry(
                    runtime.Name,
                    hostnameByAccount[runtime.Name],
                    string.Equals(runtime.Name, _routing.DefaultAccount, StringComparison.Ordinal),
                    runtime))
                .ToList();
            return new AccountSnapshot(
                new AccountRoutingSummary(_routing.BaseHostname, _routing.DefaultAccount, _routingEnabled),
                accounts);
        }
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
        CompiledAccountRouting currentRouting;
        List<AccountRuntime> currentRuntimes;
        lock (_stateGate)
        {
            currentRouting = _routing;
            currentRuntimes = [.. _runtimes.Values];
        }

        var nextConfig = new AccountRoutingConfig(
            currentRouting.BaseHostname,
            currentRouting.DefaultAccount,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [normalized] = currentRouting.DefaultAccount,
            });
        List<string> knownAccounts = currentRuntimes
            .Select(runtime => runtime.Name)
            .Where(name => !string.Equals(name, AccountRoutingCompiler.ReservedM365Target, StringComparison.Ordinal))
            .ToList();
        CompiledAccountRouting nextRouting = AccountRoutingCompiler.Compile(nextConfig, knownAccounts);

        await PersistRoutingOrFailAsync(new AccountRoutingUpdate(nextConfig), cancellationToken);
        lock (_stateGate)
        {
            _routing = nextRouting;
            _routingEnabled = true;
            AssertManagedRoutingInvariantLocked();
        }

        table.Configure(nextRouting, currentRuntimes);
        return nextRouting;
    }

    private async Task PersistRoutingOrFailAsync(AccountRoutingUpdate update, CancellationToken cancellationToken)
    {
        try
        {
            await RunPersistedAccountMutationAsync(
                () => WriteAccountRoutingAsync(update),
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
            await _transaction.CommitAsync(_paths, CancellationToken.None);
        }
        catch (Exception error)
        {
            try
            {
                await _transaction.RollbackAsync(_paths, CancellationToken.None);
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

    private async Task WriteAccountRoutingAsync(AccountRoutingUpdate update)
    {
        IReadOnlyCollection<string> knownAccounts = await ReadCredentialAccountNamesAsync(CancellationToken.None);
        await _configStore.UpdateFieldAsync(
            "accountRouting",
            stored =>
            {
                try
                {
                    AccountRoutingConfig? storedConfig = stored is { } element
                        ? AccountRoutingSchema.Parse(element)
                        : null;
                    AccountRoutingConfig rebased = RebaseAccountRoutingUpdate.Apply(storedConfig, update);
                    AccountRoutingCompiler.Compile(rebased, knownAccounts);
                    return ToJson(rebased);
                }
                catch (Exception ex)
                {
                    throw new AccountManagementException(RoutingConflictMessage, 409, ex);
                }
            },
            failOnReadError: true,
            CancellationToken.None);
    }

    private async Task<IReadOnlyCollection<string>> ReadCredentialAccountNamesAsync(CancellationToken cancellationToken)
    {
        GitHubCredentialSnapshot? snapshot = await _tokenStore.ReadAsync(_paths.CredentialsPath, _warn, cancellationToken);
        return snapshot is null ? [] : [.. snapshot.Accounts.Keys];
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
        lock (_stateGate)
        {
            AssertManagedRoutingInvariantLocked();
        }
    }

    private void AssertManagedRoutingInvariantLocked()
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
