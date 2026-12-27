namespace Ghcp.Features.DashboardAccounts;

/// <summary>Authorization instructions plus the pending completion task of one device-auth flow.</summary>
public sealed record AccountAuthenticationStart(
    AccountDeviceAuthorization Authorization,
    Task<AuthenticatedAccount> Completion);
