using Ghcp.Features.AccountRegistry;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.DashboardOverview;
using Ghcp.Kernel.DashboardWire;
using Registry = Ghcp.Features.AccountRegistry.AccountRegistry;

namespace Ghcp.Features.DashboardAccounts;

/// <summary>Account API application logic: list projection, device-auth session routes and mutations.</summary>
public sealed class DashboardAccountsHandler
{
    private readonly AccountRegistryAccessor _accounts;
    private readonly AccountAuthenticationOrchestrator _orchestrator;
    private readonly AccountRuntimeTable _table;
    private readonly DashboardQuotaCache _quotaCache;
    private readonly TimeProvider _timeProvider;

    public DashboardAccountsHandler(
        AccountRegistryAccessor accounts,
        AccountAuthenticationOrchestrator orchestrator,
        AccountRuntimeTable table,
        DashboardQuotaCache quotaCache,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(orchestrator);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(quotaCache);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _accounts = accounts;
        _orchestrator = orchestrator;
        _table = table;
        _quotaCache = quotaCache;
        _timeProvider = timeProvider;
    }

    public bool IsAvailable => _accounts.Current is not null;

    public async Task<DashboardAccountsResponse> BuildAccountsAsync(CancellationToken cancellationToken = default)
    {
        Registry registry = RequireRegistry();
        AccountSnapshot snapshot = registry.GetSnapshot();
        DateTimeOffset now = _timeProvider.GetUtcNow();
        var accounts = new List<DashboardAccount>(snapshot.Accounts.Count);
        foreach (AccountSnapshotEntry entry in snapshot.Accounts)
        {
            bool isM365 = entry.Runtime.TargetKind == AccountTargetKind.M365;
            DashboardAccountHealth health = await DashboardAccountHealthProjection.BuildAsync(
                entry.Runtime,
                now,
                _quotaCache,
                cancellationToken);
            accounts.Add(new DashboardAccount
            {
                Name = entry.Name,
                Hostname = entry.Hostname,
                IsDefault = entry.IsDefault,
                Upstream = isM365 ? "m365" : "github",
                Identity = isM365
                    ? DashboardAccountHealthProjection.M365Identity(entry.Runtime)
                    : entry.Runtime.GitHubLogin,
                Tenant = isM365
                    ? DashboardAccountHealthProjection.M365Tenant(entry.Runtime)
                    : entry.Runtime.GheDomain ?? "github.com",
                Github = health.Github,
                Copilot = health.Copilot,
                Quota = health.Quota,
            });
        }

        return new DashboardAccountsResponse
        {
            SchemaVersion = DashboardEnvelope.CurrentSchemaVersion,
            GeneratedAt = DashboardEnvelope.FormatTimestamp(now),
            BaseHostname = snapshot.Routing.BaseHostname,
            DefaultAccount = snapshot.Routing.DefaultAccount,
            RoutingEnabled = snapshot.Routing.RoutingEnabled,
            Accounts = accounts,
        };
    }

    public async Task<DashboardAccountAuthenticationResponse> BeginAddAccountAsync(
        AccountAuthenticationRequest request,
        CancellationToken cancellationToken = default)
    {
        RequireRegistry();
        AccountAuthenticationSession session = await _orchestrator.BeginAddAccountAsync(
            request,
            cancellationToken);
        return new DashboardAccountAuthenticationResponse
        {
            SchemaVersion = DashboardEnvelope.CurrentSchemaVersion,
            GeneratedAt = DashboardEnvelope.FormatTimestamp(_timeProvider.GetUtcNow()),
            Authentication = session,
        };
    }

    public DashboardAccountAuthenticationResponse? GetAuthenticationResponse(string id)
    {
        RequireRegistry();
        AccountAuthenticationSession? session = _orchestrator.GetAuthenticationSession(id);
        return session is null
            ? null
            : new DashboardAccountAuthenticationResponse
            {
                SchemaVersion = DashboardEnvelope.CurrentSchemaVersion,
                GeneratedAt = DashboardEnvelope.FormatTimestamp(_timeProvider.GetUtcNow()),
                Authentication = session,
            };
    }

    public async Task<DashboardRoutingSummaryResponse> BootstrapAccountRoutingAsync(
        AccountBootstrapRequest request,
        CancellationToken cancellationToken = default)
    {
        Registry registry = RequireRegistry();
        AccountRoutingSummary summary = await registry.BootstrapAccountRoutingAsync(
            request,
            _table,
            cancellationToken);
        return SummaryResponse(summary);
    }

    public async Task<DashboardRoutingSummaryResponse> SetDefaultAccountAsync(
        AccountRegistryDefaultRequest request,
        CancellationToken cancellationToken = default)
    {
        Registry registry = RequireRegistry();
        AccountRoutingSummary summary = await registry.SetDefaultAccountAsync(request, cancellationToken);
        return SummaryResponse(summary);
    }

    public async Task<DashboardRoutingSummaryResponse> RemoveAccountAsync(
        AccountRegistryRemoveRequest request,
        CancellationToken cancellationToken = default)
    {
        Registry registry = RequireRegistry();
        AccountRoutingSummary summary = await registry.RemoveAccountAsync(request, cancellationToken);
        return SummaryResponse(summary);
    }

    private DashboardRoutingSummaryResponse SummaryResponse(AccountRoutingSummary summary) =>
        new()
        {
            SchemaVersion = DashboardEnvelope.CurrentSchemaVersion,
            GeneratedAt = DashboardEnvelope.FormatTimestamp(_timeProvider.GetUtcNow()),
            BaseHostname = summary.BaseHostname,
            DefaultAccount = summary.DefaultAccount,
            RoutingEnabled = summary.RoutingEnabled,
        };

    private Registry RequireRegistry() =>
        _accounts.Current
        ?? throw new AccountManagementException(Registry.UnavailableMessage, 409);
}
