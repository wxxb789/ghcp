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
        Dictionary<string, AccountRuntime> nextRuntimes,
        CancellationToken cancellationToken)
    {
        GhcpConfigFile previousConfig = _configStore.Current;
        await _transaction.BeginAsync(_paths, cancellationToken);
        bool runtimeApplied = false;
        try
        {
            await _tokenStore.WriteNewAccountAsync(_paths.CredentialsPath, accountName, githubToken, gheDomain, _warn, cancellationToken);
            await WriteAccountRoutingAsync(update, GithubAccountNames(nextRuntimes), cancellationToken);
            applyRuntime();
            await _transaction.CommitAsync(_paths, cancellationToken);
        }
        catch (Exception error)
        {
            await RollbackDashboardMutationAsync(previousConfig, runtimeApplied, cancellationToken);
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
        Dictionary<string, AccountRuntime> nextRuntimes,
        CancellationToken cancellationToken)
    {
        GhcpConfigFile previousConfig = _configStore.Current;
        await _transaction.BeginAsync(_paths, cancellationToken);
        bool runtimeApplied = false;
        try
        {
            await _tokenStore.RemoveAccountAsync(
                _paths.CredentialsPath,
                accountName,
                _warn,
                cancellationToken);
            await WriteAccountRoutingAsync(update, GithubAccountNames(nextRuntimes), cancellationToken);
            applyRuntime();
            await _transaction.CommitAsync(_paths, cancellationToken);
        }
        catch (Exception error)
        {
            await RollbackDashboardMutationAsync(previousConfig, runtimeApplied, cancellationToken);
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
        Dictionary<string, AccountRuntime> nextRuntimes,
        CancellationToken cancellationToken)
    {
        GhcpConfigFile previousConfig = _configStore.Current;
        await _transaction.BeginAsync(_paths, cancellationToken);
        bool runtimeApplied = false;
        try
        {
            await WriteAccountRoutingAsync(update, GithubAccountNames(nextRuntimes), cancellationToken);
            applyRuntime();
            await _transaction.CommitAsync(_paths, cancellationToken);
        }
        catch (Exception error)
        {
            await RollbackDashboardMutationAsync(previousConfig, runtimeApplied, cancellationToken);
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
        bool runtimeApplied,
        CancellationToken cancellationToken)
    {
        if (runtimeApplied)
        {
            RepublishCommittedTable();
        }

        try
        {
            await _transaction.RollbackAsync(_paths, cancellationToken);
            _configStore.RestoreSnapshot(previousConfig);
        }
        catch (Exception rollbackError)
        {
            throw new AccountManagementException(RollbackFailureMessage, 500, rollbackError);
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
