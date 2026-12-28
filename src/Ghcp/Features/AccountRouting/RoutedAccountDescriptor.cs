namespace Ghcp.Features.AccountRouting;

/// <summary>One routed target: the plain descriptor StartCommand passes to the composition.</summary>
public sealed record RoutedAccountDescriptor(
    string AccountName,
    string? GitHubToken,
    Uri? GitHubApiBaseUrl,
    string AccountType,
    string? GheDomain = null,
    AccountTargetKind TargetKind = AccountTargetKind.Github,
    RoutedM365Settings? M365 = null);
