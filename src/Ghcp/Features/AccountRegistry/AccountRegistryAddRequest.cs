namespace Ghcp.Features.AccountRegistry;

/// <summary>One committed account addition: credential, routing target and runtime name.</summary>
public sealed record AccountRegistryAddRequest(
    string AccountName,
    string Hostname,
    string? GheDomain,
    string GitHubToken);
