using Ghcp.Features.AccountRouting;
using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.Features.AccountRegistry;

public sealed partial class AccountRegistry
{
    private async Task PersistAddAsync(
        string accountName,
        string? gheDomain,
        string githubToken,
        AccountRoutingUpdate update,
        CompiledAccountRouting nextRouting,
        Dictionary<string, AccountRuntime> nextRuntimes)
    {
        GhcpConfigFile previousConfig = _configStore.Current;
        await BeginDashboardTransactionAsync(AddFailureMessage);
        bool runtimeApplied = false;
        try
        {
            await _tokenStore.WriteNewAccountAsync(_paths.CredentialsPath, accountName, githubToken, gheDomain, _warn, CancellationToken.None);
            await WriteAccountRoutingAsync(update);
            applyRuntime();
            await _transaction.CommitAsync(_paths, CancellationToken.None);
        }
        catch (Exception error)
        {
            await RollbackDashboardMutationAsync(previousConfig, runtimeApplied);
            throw WrapDashboardFailure(error, AddFailureMessage);
        }

        void applyRuntime()
        {
            PublishRuntime(nextRouting, nextRuntimes);
            runtimeApplied = true;
        }
    }

    private async Task PersistRemoveAsync(
        string accountName,
        AccountRoutingUpdate update,
        CompiledAccountRouting nextRouting,
        Dictionary<string, AccountRuntime> nextRuntimes)
    {
        GhcpConfigFile previousConfig = _configStore.Current;
        await BeginDashboardTransactionAsync(RemoveFailureMessage);
        bool runtimeApplied = false;
        try
        {
            await _tokenStore.RemoveAccountAsync(
                _paths.CredentialsPath,
                accountName,
                _warn,
                CancellationToken.None);
            await WriteAccountRoutingAsync(update);
            applyRuntime();
            await _transaction.CommitAsync(_paths, CancellationToken.None);
        }
        catch (Exception error)
        {
            await RollbackDashboardMutationAsync(previousConfig, runtimeApplied);
            throw WrapDashboardFailure(error, RemoveFailureMessage);
        }

        void applyRuntime()
        {
            PublishRuntime(nextRouting, nextRuntimes);
            runtimeApplied = true;
        }
    }

    private async Task PersistDefaultAsync(
        AccountRoutingUpdate update,
        CompiledAccountRouting nextRouting,
        Dictionary<string, AccountRuntime> nextRuntimes)
    {
        GhcpConfigFile previousConfig = _configStore.Current;
        await BeginDashboardTransactionAsync(DefaultFailureMessage);
        bool runtimeApplied = false;
        try
        {
            await WriteAccountRoutingAsync(update);
            applyRuntime();
            await _transaction.CommitAsync(_paths, CancellationToken.None);
        }
        catch (Exception error)
        {
            await RollbackDashboardMutationAsync(previousConfig, runtimeApplied);
            throw WrapDashboardFailure(error, DefaultFailureMessage);
        }

        void applyRuntime()
        {
            PublishRuntime(nextRouting, nextRuntimes);
            runtimeApplied = true;
        }
    }

    private async Task RollbackDashboardMutationAsync(
        GhcpConfigFile previousConfig,
        bool runtimeApplied)
    {
        if (runtimeApplied)
        {
            RepublishCommittedTable();
        }

        try
        {
            await _transaction.RollbackAsync(_paths, CancellationToken.None);
            _configStore.RestoreSnapshot(previousConfig);
        }
        catch (Exception rollbackError)
        {
            throw new AccountManagementException(RollbackFailureMessage, 500, rollbackError);
        }
    }

    private async Task BeginDashboardTransactionAsync(string failureMessage)
    {
        try
        {
            await _transaction.BeginAsync(_paths, CancellationToken.None);
        }
        catch (Exception error)
        {
            throw WrapDashboardFailure(error, failureMessage);
        }
    }

    private static AccountManagementException WrapDashboardFailure(Exception error, string failureMessage) =>
        error is AccountManagementException management
            ? management
            : new AccountManagementException(failureMessage, 500, error);

    private void PublishRuntime(
        CompiledAccountRouting routing,
        IReadOnlyDictionary<string, AccountRuntime> runtimes)
    {
        _applyRuntime?.Invoke(routing, [.. runtimes.Values]);
    }

    private void RepublishCommittedTable()
    {
        Action<CompiledAccountRouting, IReadOnlyCollection<AccountRuntime>>? apply = _applyRuntime;
        if (apply is null)
        {
            return;
        }

        CompiledAccountRouting routing;
        List<AccountRuntime> runtimes;
        lock (_stateGate)
        {
            routing = _routing;
            runtimes = [.. _runtimes.Values];
        }

        apply(routing, runtimes);
    }
}
