namespace Ghcp.Features.DashboardAccounts;

/// <summary>One add-account authentication request from the Dashboard API.</summary>
public sealed record AccountAuthenticationRequest(
    string AccountName,
    string Hostname,
    string? GheDomain = null);
