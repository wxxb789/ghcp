namespace Ghcp.Features.AccountRouting;

/// <summary>One credential account handed to the routed startup composition as plain data.</summary>
public sealed record RoutedAccountCredential(string AccountName, string GitHubToken, string? GheDomain);
