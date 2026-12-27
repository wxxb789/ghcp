namespace Ghcp.Features.DashboardAccounts;

/// <summary>One validated begin request handed to the Hosting device-authentication flow.</summary>
public sealed record AccountAuthenticationStartRequest(
    string AccountName,
    string Hostname,
    string? GheDomain);
