namespace Ghcp.Features.DashboardRefresh;

/// <summary>Reloads the bound runtime's model catalog, preserving the prior catalog on failure.</summary>
public interface IAccountModelRefresher
{
    Task RefreshAsync(CancellationToken cancellationToken);
}
