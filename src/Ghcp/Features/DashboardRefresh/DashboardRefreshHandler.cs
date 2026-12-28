using Ghcp.Features.AccountRegistry;
using Ghcp.Features.DashboardOverview;
using Ghcp.Kernel.DashboardWire;
using Registry = Ghcp.Features.AccountRegistry.AccountRegistry;

namespace Ghcp.Features.DashboardRefresh;

/// <summary>Route application logic for <c>POST /dashboard/api/refresh</c>.</summary>
public class DashboardRefreshHandler
{
    private readonly AccountRegistryAccessor _accounts;
    private readonly DashboardMetadataRefresher _refresher;
    private readonly DashboardQuotaCache _quotaCache;
    private readonly TimeProvider _timeProvider;

    public DashboardRefreshHandler(
        AccountRegistryAccessor accounts,
        DashboardMetadataRefresher refresher,
        DashboardQuotaCache quotaCache,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(refresher);
        ArgumentNullException.ThrowIfNull(quotaCache);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _accounts = accounts;
        _refresher = refresher;
        _quotaCache = quotaCache;
        _timeProvider = timeProvider;
    }

    public virtual async Task<MetadataRefreshResponse> RefreshAsync(DashboardRefreshRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Registry registry = _accounts.Current
            ?? throw new AccountManagementException(Registry.UnavailableMessage, 409);
        AccountSnapshot snapshot = registry.GetSnapshot();
        if (!snapshot.Routing.RoutingEnabled)
        {
            throw new AccountManagementException(Registry.UnavailableMessage, 409);
        }

        DashboardMetadataRefreshResult result = await _refresher
            .Refresh(snapshot.Accounts, _quotaCache)
            .ConfigureAwait(false);
        return new MetadataRefreshResponse
        {
            SchemaVersion = DashboardEnvelope.CurrentSchemaVersion,
            GeneratedAt = DashboardEnvelope.FormatTimestamp(_timeProvider.GetUtcNow()),
            Status = result.Status,
            Accounts = result.Accounts,
        };
    }
}
