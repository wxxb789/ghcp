namespace Ghcp.Features.AccountRegistry;

public sealed record LegacyAccountMigrationDecision(
    string? EffectiveDomain,
    LegacyAccountMigration? Migration,
    string? UnavailableWarning);
