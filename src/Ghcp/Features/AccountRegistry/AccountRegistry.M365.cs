using Ghcp.Features.AccountRouting;
using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.M365BrokerCredential;
using Ghcp.Features.M365Target;
using Target = Ghcp.Features.M365Target.M365Target;

namespace Ghcp.Features.AccountRegistry;

public sealed partial class AccountRegistry
{
    public const string DefaultM365Hostname = "m365.localhost";
    public const string InvalidM365TargetSettingsMessage = "Invalid M365 target settings.";
    public const string M365AlreadyRegisteredMessage = "The M365 target is already registered.";
    public const string M365NotRegisteredMessage = "The M365 target is not registered.";
    public const string M365OnlyTargetMessage = "The M365 target is the only target and cannot be removed.";
    public const string M365DefaultTargetMessage = "Choose another default target before removing the M365 target.";
    public const string M365PersistenceUnavailableMessage = "This process cannot persist target changes.";
    public const string M365UpdateFailureMessage = "Could not update the M365 target.";
    public const string M365RegisterFailureMessage = "Could not register the M365 target.";
    public const string M365RemoveFailureMessage = "Could not remove the M365 target.";

    public M365Config? CurrentM365Config => _configStore.Current.M365;

    public async Task RegisterM365TargetAsync(
        M365TargetInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ThrowIfStopped();
        M365TargetInput parsed = input.Parse();
        await RunMutationAsync(async () =>
        {
            ThrowIfStopped();
            CompiledAccountRouting previousRouting;
            Dictionary<string, AccountRuntime> currentRuntimes;
            lock (_stateGate)
            {
                if (_runtimes.ContainsKey(AccountRoutingCompiler.ReservedM365Target))
                {
                    throw new AccountManagementException(M365AlreadyRegisteredMessage, 409);
                }

                previousRouting = _routing;
                currentRuntimes = new Dictionary<string, AccountRuntime>(_runtimes, StringComparer.Ordinal);
            }

            Func<RoutedM365Settings, string?, bool, AccountRuntime> factory = RequireM365Persistence();
            string hostname = parsed.Hostname ?? DefaultM365Hostname;
            AssertM365HostnameAvailable(hostname);
            M365Config? saved = _configStore.Current.M365;
            string? configAccount = parsed.AccountSpecified ? NormalizeAccountSelection(parsed.Account) : saved?.Account;
            string? primaryAccount = parsed.AccountSpecified
                ? NormalizeAccountSelection(parsed.Account) ?? _mscAuthAccount
                : _mscAuthAccount ?? saved?.Account;
            Uri endpoint = parsed.Endpoint is { } selectedEndpoint
                ? new Uri(selectedEndpoint, UriKind.Absolute)
                : M365TargetEndpoints.Selected(saved);
            var options = new M365BrokerOptions(
                saved?.AuthBackends ?? M365BrokerOptions.Default.AuthBackends,
                primaryAccount,
                configAccount,
                saved?.Upn);
            AccountRuntime runtime = factory(new RoutedM365Settings(options, endpoint), hostname, IsDefault(previousRouting, AccountRoutingCompiler.ReservedM365Target));
            var nextRuntimes = new Dictionary<string, AccountRuntime>(currentRuntimes, StringComparer.Ordinal)
            {
                [AccountRoutingCompiler.ReservedM365Target] = runtime,
            };
            AccountRoutingConfig previousConfig = ToRoutingConfig(previousRouting);
            AccountRoutingConfig nextConfig = WithHostname(
                previousConfig,
                hostname,
                AccountRoutingCompiler.ReservedM365Target);
            CompiledAccountRouting nextRouting = AccountRoutingCompiler.Compile(
                nextConfig,
                GithubAccountNames(nextRuntimes));
            var update = new M365TargetUpdate(
                new AccountRoutingUpdate(nextConfig, previousConfig),
                ConfigUpdateFor(parsed));
            bool committed = false;
            try
            {
                await PersistM365TargetAsync(update, static () => { }, M365RegisterFailureMessage, cancellationToken);
                committed = true;
                await InitializeM365RuntimeAsync(runtime, CancellationToken.None);
                PublishRuntime(nextRouting, nextRuntimes);
                lock (_stateGate)
                {
                    _routing = nextRouting;
                    _runtimes = nextRuntimes;
                    if (RefreshCleanupFor(runtime) is { } cleanup)
                    {
                        _refreshCleanups[AccountRoutingCompiler.ReservedM365Target] = cleanup;
                    }
                }
            }
            catch (Exception error)
            {
                if (!committed)
                {
                    DisposeRuntime(runtime);
                }

                if (error is AccountManagementException)
                {
                    throw;
                }

                throw new AccountManagementException(M365RegisterFailureMessage, 500, error);
            }

            return true;
        });
    }

    public async Task RemoveM365TargetAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfStopped();
        await RunMutationAsync(async () =>
        {
            ThrowIfStopped();
            await RemoveM365TargetCoreAsync(cancellationToken);
            return true;
        });
    }

    public async Task ConfigureM365TargetAsync(
        M365TargetInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ThrowIfStopped();
        M365TargetInput parsed = input.Parse();
        await RunMutationAsync(async () =>
        {
            ThrowIfStopped();
            AccountRuntime? currentRuntime;
            lock (_stateGate)
            {
                currentRuntime = _runtimes.GetValueOrDefault(AccountRoutingCompiler.ReservedM365Target);
            }

            Func<RoutedM365Settings, string?, bool, AccountRuntime> factory = RequireM365Persistence();
            if (currentRuntime is null)
            {
                if (parsed.AccountSpecified
                    || parsed.Hostname is not null
                    || (parsed.Endpoint is null && parsed.Endpoints is null))
                {
                    throw new AccountManagementException(M365NotRegisteredMessage, 404);
                }

                var configOnly = new M365TargetUpdate(null, ConfigUpdateFor(parsed));
                await PersistM365TargetAsync(configOnly, static () => { }, M365UpdateFailureMessage, cancellationToken);
                return true;
            }

            Target target = RequireM365Target(currentRuntime);
            AccountRuntime previousRuntime = currentRuntime;
            CompiledAccountRouting previousRouting;
            Dictionary<string, AccountRuntime> currentRuntimes;
            lock (_stateGate)
            {
                previousRouting = _routing;
                currentRuntimes = new Dictionary<string, AccountRuntime>(_runtimes, StringComparer.Ordinal);
            }

            string currentHostname = DedicatedHostname(previousRouting, AccountRoutingCompiler.ReservedM365Target);
            string hostname = parsed.Hostname ?? currentHostname;
            AssertM365HostnameAvailable(hostname);
            M365Config? saved = _configStore.Current.M365;
            M365BrokerOptions previousOptions = target.Options;
            string? configAccount = parsed.AccountSpecified ? NormalizeAccountSelection(parsed.Account) : saved?.Account;
            string? primaryAccount = parsed.AccountSpecified
                ? NormalizeAccountSelection(parsed.Account) ?? _mscAuthAccount
                : previousOptions.MscAuthAccount ?? previousOptions.Account ?? _mscAuthAccount;
            var nextOptions = new M365BrokerOptions(
                saved?.AuthBackends ?? M365BrokerOptions.Default.AuthBackends,
                primaryAccount,
                configAccount,
                saved?.Upn);
            Uri nextEndpoint = parsed.Endpoint is { } selectedEndpoint
                ? new Uri(selectedEndpoint, UriKind.Absolute)
                : target.Endpoint;
            bool endpointChanged = !UriEquals(nextEndpoint, target.Endpoint);
            bool optionsChanged = !OptionsEqual(previousOptions, nextOptions);
            bool defaultIsM365 = IsDefault(previousRouting, AccountRoutingCompiler.ReservedM365Target);
            AccountRuntime? replacement = null;
            var nextRuntimes = new Dictionary<string, AccountRuntime>(currentRuntimes, StringComparer.Ordinal);
            if (endpointChanged)
            {
                replacement = factory(new RoutedM365Settings(nextOptions, nextEndpoint), hostname, defaultIsM365);
                nextRuntimes[AccountRoutingCompiler.ReservedM365Target] = replacement;
            }

            AccountRoutingConfig previousConfig = ToRoutingConfig(previousRouting);
            AccountRoutingConfig nextConfig = NextM365RoutingConfig(previousConfig, parsed.Hostname, hostname);
            bool routingChanged = !HostnamesEqual(previousConfig.Hostnames, nextConfig.Hostnames);
            CompiledAccountRouting nextRouting = AccountRoutingCompiler.Compile(
                nextConfig,
                GithubAccountNames(nextRuntimes));
            var update = new M365TargetUpdate(
                routingChanged ? new AccountRoutingUpdate(nextConfig, previousConfig) : null,
                ConfigUpdateFor(parsed));
            bool optionsApplied = false;
            bool committed = false;
            try
            {
                await PersistM365TargetAsync(
                    update,
                    () =>
                    {
                        if (optionsChanged && replacement is null)
                        {
                            target.UpdateOptions(nextOptions);
                            optionsApplied = true;
                        }

                        if (endpointChanged || optionsChanged || routingChanged)
                        {
                            PublishRuntime(nextRouting, nextRuntimes);
                        }
                    },
                    M365UpdateFailureMessage,
                    cancellationToken);
                committed = true;
                if (replacement is not null)
                {
                    await InitializeM365RuntimeAsync(replacement, CancellationToken.None);
                }

                Action? droppedCleanup = null;
                lock (_stateGate)
                {
                    _routing = nextRouting;
                    _runtimes = nextRuntimes;
                    if (replacement is not null)
                    {
                        _refreshCleanups.Remove(AccountRoutingCompiler.ReservedM365Target, out droppedCleanup);
                        if (RefreshCleanupFor(replacement) is { } cleanup)
                        {
                            _refreshCleanups[AccountRoutingCompiler.ReservedM365Target] = cleanup;
                        }
                    }
                }

                if (replacement is not null)
                {
                    DisposeDroppedRuntime(previousRuntime, droppedCleanup);
                }
            }
            catch (Exception error)
            {
                if (!committed)
                {
                    if (replacement is not null)
                    {
                        DisposeRuntime(replacement);
                    }

                    if (optionsApplied)
                    {
                        target.UpdateOptions(previousOptions);
                    }
                }

                if (error is AccountManagementException)
                {
                    throw;
                }

                throw new AccountManagementException(M365UpdateFailureMessage, 500, error);
            }

            return true;
        });
    }

    public async Task PersistM365TargetAsync(
        M365TargetUpdate update,
        Action applyRuntime,
        string failureMessage,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(applyRuntime);
        ArgumentException.ThrowIfNullOrWhiteSpace(failureMessage);

        GhcpConfigFile previousConfig = _configStore.Current;
        await BeginDashboardTransactionAsync(failureMessage);
        bool runtimeApplied = false;
        try
        {
            if (update.Routing is { } routing)
            {
                await WriteAccountRoutingAsync(routing);
            }

            if (update.Config is { HasChanges: true } config)
            {
                await _configStore.UpdateM365Async(config, failOnReadError: true, CancellationToken.None);
            }

            applyRuntime();
            runtimeApplied = true;
            await _transaction.CommitAsync(_paths, CancellationToken.None);
        }
        catch (Exception error)
        {
            await RollbackDashboardMutationAsync(previousConfig, runtimeApplied);
            throw WrapDashboardFailure(error, failureMessage);
        }
    }

    private async Task<AccountRoutingSummary> RemoveM365TargetCoreAsync(CancellationToken cancellationToken)
    {
        CompiledAccountRouting previousRouting;
        Dictionary<string, AccountRuntime> currentRuntimes;
        lock (_stateGate)
        {
            if (!_runtimes.ContainsKey(AccountRoutingCompiler.ReservedM365Target))
            {
                throw new AccountManagementException(M365NotRegisteredMessage, 404);
            }

            if (_runtimes.Count == 1)
            {
                throw new AccountManagementException(M365OnlyTargetMessage, 409);
            }

            if (string.Equals(
                _routing.DefaultAccount,
                AccountRoutingCompiler.ReservedM365Target,
                StringComparison.Ordinal))
            {
                throw new AccountManagementException(M365DefaultTargetMessage, 409);
            }

            previousRouting = _routing;
            currentRuntimes = new Dictionary<string, AccountRuntime>(_runtimes, StringComparer.Ordinal);
        }

        _ = RequireM365Persistence();
        AccountRuntime removed = currentRuntimes[AccountRoutingCompiler.ReservedM365Target];
        var nextRuntimes = new Dictionary<string, AccountRuntime>(currentRuntimes, StringComparer.Ordinal);
        nextRuntimes.Remove(AccountRoutingCompiler.ReservedM365Target);
        AccountRoutingConfig previousConfig = ToRoutingConfig(previousRouting);
        AccountRoutingConfig nextConfig = WithoutTarget(previousConfig, AccountRoutingCompiler.ReservedM365Target);
        CompiledAccountRouting nextRouting = AccountRoutingCompiler.Compile(
            nextConfig,
            GithubAccountNames(nextRuntimes));
        var update = new M365TargetUpdate(new AccountRoutingUpdate(nextConfig, previousConfig), null);
        await PersistM365TargetAsync(
            update,
            () => PublishRuntime(nextRouting, nextRuntimes),
            M365RemoveFailureMessage,
            cancellationToken);
        Action? cleanup;
        lock (_stateGate)
        {
            _routing = nextRouting;
            _runtimes = nextRuntimes;
            _refreshCleanups.Remove(AccountRoutingCompiler.ReservedM365Target, out cleanup);
        }

        DisposeDroppedRuntime(removed, cleanup);
        return GetRoutingSummary();
    }

    private Func<RoutedM365Settings, string?, bool, AccountRuntime> RequireM365Persistence()
    {
        Func<RoutedM365Settings, string?, bool, AccountRuntime>? factory = _m365RuntimeFactory;
        if (factory is null)
        {
            throw new AccountManagementException(M365PersistenceUnavailableMessage, 409);
        }

        return factory;
    }

    private void AssertM365HostnameAvailable(string hostname)
    {
        string? owner;
        lock (_stateGate)
        {
            owner = _routing.Hostnames.TryGetValue(hostname, out string? existing) ? existing : null;
        }

        if (owner is not null && !string.Equals(owner, AccountRoutingCompiler.ReservedM365Target, StringComparison.Ordinal))
        {
            throw new AccountManagementException(
                $"Hostname \"{hostname}\" already reaches account \"{owner}\".",
                409);
        }

        if (owner is null && IsHostnameReserved(hostname))
        {
            throw new AccountManagementException(
                $"Hostname \"{hostname}\" is reserved by an account authentication in progress.",
                409);
        }
    }

    private static M365ConfigUpdate ConfigUpdateFor(M365TargetInput input)
    {
        IReadOnlyList<Uri>? endpoints = input.Endpoints?.Select(static value => new Uri(value, UriKind.Absolute)).ToList();
        return new M365ConfigUpdate
        {
            HasAccount = input.AccountSpecified,
            Account = input.AccountSpecified ? NormalizeAccountSelection(input.Account) : null,
            HasEndpoint = input.Endpoint is not null,
            Endpoint = input.Endpoint is null ? null : new Uri(input.Endpoint, UriKind.Absolute),
            HasEndpoints = input.Endpoints is not null,
            Endpoints = endpoints,
        };
    }

    private static string? NormalizeAccountSelection(string? account) =>
        string.IsNullOrEmpty(account) ? null : account;

    private static bool IsDefault(CompiledAccountRouting routing, string accountName) =>
        string.Equals(routing.DefaultAccount, accountName, StringComparison.Ordinal);

    private static bool UriEquals(Uri left, Uri right) =>
        string.Equals(left.AbsoluteUri, right.AbsoluteUri, StringComparison.Ordinal);

    private static bool OptionsEqual(M365BrokerOptions left, M365BrokerOptions right) =>
        string.Equals(left.MscAuthAccount, right.MscAuthAccount, StringComparison.Ordinal)
        && string.Equals(left.Account, right.Account, StringComparison.Ordinal)
        && string.Equals(left.Upn, right.Upn, StringComparison.Ordinal)
        && left.AuthBackends.SequenceEqual(right.AuthBackends, StringComparer.Ordinal);

    private static AccountRoutingConfig NextM365RoutingConfig(
        AccountRoutingConfig previous,
        string? requestedHostname,
        string defaultHostname)
    {
        if (requestedHostname is null)
        {
            return previous;
        }

        var hostnames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string host, string account) in previous.Hostnames)
        {
            if (!string.Equals(account, AccountRoutingCompiler.ReservedM365Target, StringComparison.Ordinal))
            {
                hostnames[host] = account;
            }
        }

        hostnames[defaultHostname] = AccountRoutingCompiler.ReservedM365Target;
        return new AccountRoutingConfig(previous.BaseHostname, previous.DefaultAccount, hostnames);
    }

    private static bool HostnamesEqual(
        IReadOnlyDictionary<string, string> left,
        IReadOnlyDictionary<string, string> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        foreach ((string host, string account) in left)
        {
            if (!right.TryGetValue(host, out string? other) || !string.Equals(account, other, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static Target RequireM365Target(AccountRuntime runtime) =>
        runtime.Bearer as Target
        ?? throw new InvalidOperationException("The M365 runtime is missing its target bearer.");

    private static async Task InitializeM365RuntimeAsync(AccountRuntime runtime, CancellationToken cancellationToken)
    {
        if (runtime.Bearer is Target target)
        {
            await target.InitializeAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static void DisposeRuntime(AccountRuntime runtime)
    {
        if (runtime.Bearer is IAsyncDisposable disposable)
        {
            try
            {
                disposable.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            catch (Exception)
            {
            }
        }
    }

    private static void DisposeDroppedRuntime(AccountRuntime runtime, Action? cleanup)
    {
        try
        {
            if (cleanup is not null)
            {
                cleanup();
            }
            else
            {
                DisposeRuntime(runtime);
            }
        }
        finally
        {
            runtime.ResponsesEmulator?.Dispose();
        }
    }

    private static string DedicatedHostname(CompiledAccountRouting routing, string accountName)
    {
        foreach ((string hostname, string account) in routing.Hostnames)
        {
            if (string.Equals(account, accountName, StringComparison.Ordinal))
            {
                return hostname;
            }
        }

        throw new InvalidOperationException(
            $"Dashboard account management requires exactly one dedicated hostname for account {AccountRoutingCompiler.Quote(accountName)}.");
    }
}
