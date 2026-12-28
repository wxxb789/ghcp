namespace Ghcp.Features.DashboardRefresh;

/// <summary>Refreshes the bound runtime's GitHub identity and validation timestamp.</summary>
public interface IAccountIdentityRefresher
{
    Task RefreshAsync(CancellationToken cancellationToken);
}
