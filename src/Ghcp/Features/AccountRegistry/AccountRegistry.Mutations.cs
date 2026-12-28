using Ghcp.Features.AccountRouting;
using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.Features.AccountRegistry;

public sealed partial class AccountRegistry
{
    public const string ShuttingDownMessage = "Account management is shutting down.";
    public const string UnavailableMessage = "Account management is unavailable for this process configuration.";
    public const string AddFailureMessage = "Could not add the account.";
    public const string RemoveFailureMessage = "Could not remove the account.";
    public const string DefaultFailureMessage = "Could not switch the default account.";
    public const string AddRoutingDisabledMessage = "Enable named-account routing before adding another account.";
    public const string DefaultRoutingDisabledMessage =
        "Enable named-account routing before changing the default account.";
    public const string AlreadyEnabledMessage = "Named-account routing is already enabled.";
    public const string RemoveDefaultOrOnlyMessage =
        "Choose another default target before removing this account.";

    public void ThrowIfStopped()
    {
        if (_stopped)
        {
            throw new AccountManagementException(ShuttingDownMessage, 503);
        }
    }

    public void BeginStop() => _stopped = true;

    public async Task StopAsync()
    {
        BeginStop();
        Task tail;
        lock (_mutationGate)
        {
            tail = _mutationTail;
        }

        try
        {
            await tail.ConfigureAwait(false);
        }
        catch
        {
        }

        Action[] cleanups;
        lock (_stateGate)
        {
            cleanups = [.. _refreshCleanups.Values];
            _refreshCleanups.Clear();
        }

        foreach (Action cleanup in cleanups)
        {
            cleanup();
        }
    }

    public bool IsKnownAccount(string accountName)
    {
        lock (_stateGate)
        {
            return _knownAccountNames.Contains(accountName);
        }
    }

    public bool HasHostname(string hostname)
    {
        lock (_stateGate)
        {
            return _routing.Hostnames.ContainsKey(hostname);
        }
    }

    public void ReserveAuthentication(string accountName, string hostname)
    {
        lock (_reservationGate)
        {
            _reservedAccountNames.Add(accountName);
            _reservedHostnames.Add(hostname);
        }
    }

    public void ReleaseAuthentication(string accountName, string hostname)
    {
        lock (_reservationGate)
        {
            _reservedAccountNames.Remove(accountName);
            _reservedHostnames.Remove(hostname);
        }
    }

    public bool IsAccountReserved(string accountName)
    {
        lock (_reservationGate)
        {
            return _reservedAccountNames.Contains(accountName);
        }
    }

    public bool IsHostnameReserved(string hostname)
    {
        lock (_reservationGate)
        {
            return _reservedHostnames.Contains(hostname);
        }
    }

    public int ReservedAccountCount
    {
        get
        {
            lock (_reservationGate)
            {
                return _reservedAccountNames.Count;
            }
        }
    }

    public async Task<AccountRuntime> AddAccountAsync(
        AccountRegistryAddRequest request,
        AccountRuntime runtime,
        Action? refreshCleanup = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(runtime);
        (string accountName, string hostname, string? gheDomain) = ValidateAddRequest(request);
        if (!string.Equals(runtime.Name, accountName, StringComparison.Ordinal))
        {
            throw new ArgumentException("The account runtime name must match the request account name.", nameof(runtime));
        }

        return await RunMutationAsync(async () =>
        {
            ThrowIfStopped();
            (string normalizedName, string normalizedHostname, string? normalizedGhe) = ValidateAddRequest(request);
            CompiledAccountRouting previousRouting;
            Dictionary<string, AccountRuntime> currentRuntimes;
            lock (_stateGate)
            {
                previousRouting = _routing;
                currentRuntimes = new Dictionary<string, AccountRuntime>(_runtimes, StringComparer.Ordinal);
            }

            var nextRuntimes = new Dictionary<string, AccountRuntime>(currentRuntimes, StringComparer.Ordinal)
            {
                [normalizedName] = runtime,
            };
            AccountRoutingConfig previousConfig = ToRoutingConfig(previousRouting);
            AccountRoutingConfig nextConfig = WithHostname(previousConfig, normalizedHostname, normalizedName);
            CompiledAccountRouting nextRouting = AccountRoutingCompiler.Compile(
                nextConfig,
                GithubAccountNames(nextRuntimes));
            var update = new AccountRoutingUpdate(nextConfig, previousConfig);
            await PersistAddAsync(
                normalizedName,
                normalizedGhe ?? gheDomain,
                request.GitHubToken,
                update,
                nextRouting,
                nextRuntimes);
            lock (_stateGate)
            {
                _routing = nextRouting;
                _runtimes = nextRuntimes;
                _knownAccountNames.Add(normalizedName);
                if ((refreshCleanup ?? RefreshCleanupFor(runtime)) is { } cleanup)
                {
                    _refreshCleanups[normalizedName] = cleanup;
                }
            }

            return runtime;
        });
    }

    public async Task<AccountRoutingSummary> RemoveAccountAsync(
        AccountRegistryRemoveRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ThrowIfStopped();
        string accountName = AccountManagementValidation.ParseAccountName(request.AccountName);
        return await RunMutationAsync(async () =>
        {
            ThrowIfStopped();
            if (string.Equals(accountName, AccountRoutingCompiler.ReservedM365Target, StringComparison.Ordinal))
            {
                return await RemoveM365TargetCoreAsync(cancellationToken);
            }

            if (IsAccountReserved(accountName))
            {
                throw new AccountManagementException(
                    $"Account \"{accountName}\" is being authenticated.",
                    409);
            }

            CompiledAccountRouting previousRouting;
            Dictionary<string, AccountRuntime> currentRuntimes;
            AccountRuntime removed;
            lock (_stateGate)
            {
                if (!_runtimes.ContainsKey(accountName))
                {
                    throw new AccountManagementException(
                        $"Account \"{accountName}\" does not exist.",
                        404);
                }

                if (_runtimes.Count == 1
                    || string.Equals(accountName, _routing.DefaultAccount, StringComparison.Ordinal))
                {
                    throw new AccountManagementException(RemoveDefaultOrOnlyMessage, 409);
                }

                previousRouting = _routing;
                currentRuntimes = new Dictionary<string, AccountRuntime>(_runtimes, StringComparer.Ordinal);
                removed = currentRuntimes[accountName];
            }

            var nextRuntimes = new Dictionary<string, AccountRuntime>(currentRuntimes, StringComparer.Ordinal);
            nextRuntimes.Remove(accountName);
            AccountRoutingConfig previousConfig = ToRoutingConfig(previousRouting);
            AccountRoutingConfig nextConfig = WithoutTarget(previousConfig, accountName);
            CompiledAccountRouting nextRouting = AccountRoutingCompiler.Compile(
                nextConfig,
                GithubAccountNames(nextRuntimes));
            var update = new AccountRoutingUpdate(nextConfig, previousConfig);
            await PersistRemoveAsync(
                accountName,
                update,
                nextRouting,
                nextRuntimes);
            Action? cleanup;
            lock (_stateGate)
            {
                _routing = nextRouting;
                _runtimes = nextRuntimes;
                _knownAccountNames.Remove(accountName);
                _refreshCleanups.Remove(accountName, out cleanup);
            }

            try
            {
                cleanup?.Invoke();
            }
            finally
            {
                removed.ResponsesEmulator?.Dispose();
            }

            return GetRoutingSummary();
        });
    }

    public async Task<AccountRoutingSummary> SetDefaultAccountAsync(
        AccountRegistryDefaultRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ThrowIfStopped();
        if (!RoutingEnabled)
        {
            throw new AccountManagementException(DefaultRoutingDisabledMessage, 409);
        }

        string accountName = AccountManagementValidation.ParseAccountName(request.AccountName);
        return await RunMutationAsync(async () =>
        {
            ThrowIfStopped();
            CompiledAccountRouting previousRouting;
            Dictionary<string, AccountRuntime> currentRuntimes;
            lock (_stateGate)
            {
                if (!_runtimes.ContainsKey(accountName))
                {
                    throw new AccountManagementException(
                        $"Account \"{accountName}\" does not exist.",
                        404);
                }

                if (string.Equals(accountName, _routing.DefaultAccount, StringComparison.Ordinal))
                {
                    return new AccountRoutingSummary(
                        _routing.BaseHostname,
                        _routing.DefaultAccount,
                        _routingEnabled);
                }

                previousRouting = _routing;
                currentRuntimes = new Dictionary<string, AccountRuntime>(_runtimes, StringComparer.Ordinal);
            }

            AccountRoutingConfig previousConfig = ToRoutingConfig(previousRouting);
            var nextConfig = new AccountRoutingConfig(
                previousConfig.BaseHostname,
                accountName,
                new Dictionary<string, string>(previousConfig.Hostnames, StringComparer.Ordinal));
            CompiledAccountRouting nextRouting = AccountRoutingCompiler.Compile(
                nextConfig,
                GithubAccountNames(currentRuntimes));
            var update = new AccountRoutingUpdate(nextConfig, previousConfig);
            await PersistDefaultAsync(update, nextRouting, currentRuntimes);
            lock (_stateGate)
            {
                _routing = nextRouting;
            }

            return GetRoutingSummary();
        });
    }

    public async Task<AccountRoutingSummary> BootstrapAccountRoutingAsync(
        AccountBootstrapRequest request,
        AccountRuntimeTable table,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(table);
        ThrowIfStopped();
        string hostname = AccountManagementValidation.ParseHostname(request.Hostname);
        return await RunMutationAsync(async () =>
        {
            ThrowIfStopped();
            if (RoutingEnabled)
            {
                throw new AccountManagementException(AlreadyEnabledMessage, 409);
            }

            if (string.Equals(hostname, BaseHostname, StringComparison.Ordinal))
            {
                throw new AccountManagementException(
                    AccountManagementValidation.DedicatedHostnameBaseMessage,
                    400);
            }

            await BootstrapRoutingAsync(hostname, table, CancellationToken.None);
            return GetRoutingSummary();
        });
    }

    private (string AccountName, string Hostname, string? GheDomain) ValidateAddRequest(
        AccountRegistryAddRequest request)
    {
        ThrowIfStopped();
        if (!RoutingEnabled)
        {
            throw new AccountManagementException(AddRoutingDisabledMessage, 409);
        }

        string accountName = AccountManagementValidation.ParseAccountName(request.AccountName);
        string hostname = AccountManagementValidation.ParseHostname(request.Hostname);
        string? gheDomain = AccountManagementValidation.ParseGheDomain(request.GheDomain);
        if (string.Equals(accountName, AccountRoutingCompiler.ReservedM365Target, StringComparison.Ordinal))
        {
            throw new AccountManagementException(AccountManagementValidation.ReservedM365AddMessage, 409);
        }

        if (string.Equals(hostname, BaseHostname, StringComparison.Ordinal))
        {
            throw new AccountManagementException(
                AccountManagementValidation.DedicatedHostnameBaseMessage,
                400);
        }

        if (IsKnownAccount(accountName))
        {
            throw new AccountManagementException(
                $"Account \"{accountName}\" already exists or is being authenticated.",
                409);
        }

        if (HasHostname(hostname))
        {
            throw new AccountManagementException(
                $"Hostname \"{hostname}\" is already configured or reserved.",
                409);
        }

        return (accountName, hostname, gheDomain);
    }

    private static IReadOnlyCollection<string> GithubAccountNames(
        IReadOnlyDictionary<string, AccountRuntime> runtimes) =>
        [.. runtimes.Keys.Where(name =>
            !string.Equals(name, AccountRoutingCompiler.ReservedM365Target, StringComparison.Ordinal))];

    private static AccountRoutingConfig ToRoutingConfig(CompiledAccountRouting routing) =>
        new(
            routing.BaseHostname,
            routing.DefaultAccount,
            new Dictionary<string, string>(routing.Hostnames, StringComparer.Ordinal));

    private static AccountRoutingConfig WithHostname(
        AccountRoutingConfig config,
        string hostname,
        string accountName)
    {
        var hostnames = new Dictionary<string, string>(config.Hostnames, StringComparer.Ordinal)
        {
            [hostname] = accountName,
        };
        return new AccountRoutingConfig(config.BaseHostname, config.DefaultAccount, hostnames);
    }

    private static AccountRoutingConfig WithoutTarget(AccountRoutingConfig config, string accountName)
    {
        var hostnames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string hostname, string target) in config.Hostnames)
        {
            if (!string.Equals(target, accountName, StringComparison.Ordinal))
            {
                hostnames[hostname] = target;
            }
        }

        return new AccountRoutingConfig(config.BaseHostname, config.DefaultAccount, hostnames);
    }

    private Task<T> RunMutationAsync<T>(Func<Task<T>> mutation)
    {
        lock (_mutationGate)
        {
            Task previous = _mutationTail;
            Task<T> result = RunAfterAsync(previous, mutation);
            _mutationTail = result.ContinueWith(
                static task => { _ = task.Exception; },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return result;
        }
    }

    private static async Task<T> RunAfterAsync<T>(Task previous, Func<Task<T>> mutation)
    {
        try
        {
            await previous.ConfigureAwait(false);
        }
        catch
        {
        }

        return await mutation().ConfigureAwait(false);
    }
}
