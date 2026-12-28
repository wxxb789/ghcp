using Ghcp.Features.AccountRouting;
using Ghcp.Features.DashboardRefresh;

namespace Ghcp.Hosting;

/// <summary>Hosting model delegate: reloads the bound runtime's catalog, preserving the prior one on failure.</summary>
public sealed class AccountModelRefresher : IAccountModelRefresher
{
    private readonly AccountRuntimeAccessor _accessor;

    public AccountModelRefresher(AccountRuntimeAccessor accessor)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        _accessor = accessor;
    }

    public Task RefreshAsync(CancellationToken cancellationToken) =>
        _accessor.Current.Catalog.InitializeAsync(cancellationToken);
}
