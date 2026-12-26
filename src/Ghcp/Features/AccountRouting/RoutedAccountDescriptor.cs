namespace Ghcp.Features.AccountRouting;

/// <summary>One routed GitHub target: the plain descriptor StartCommand passes to the composition.</summary>
public sealed record RoutedAccountDescriptor(
    string AccountName,
    string GitHubToken,
    Uri GitHubApiBaseUrl,
    string AccountType,
    string? GheDomain = null);
