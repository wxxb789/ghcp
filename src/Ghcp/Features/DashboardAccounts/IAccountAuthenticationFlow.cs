namespace Ghcp.Features.DashboardAccounts;

/// <summary>
/// Hosting-supplied device-authentication flow: runtime creation, device code, token polling,
/// GitHub identity, Copilot activation and model loading stay outside the DashboardAccounts slice
/// so it has no GitHubDeviceFlow/CopilotTokenExchange edge.
/// </summary>
public interface IAccountAuthenticationFlow
{
    Task<AccountAuthenticationStart> BeginAsync(
        AccountAuthenticationStartRequest request,
        CancellationToken cancellationToken);
}
