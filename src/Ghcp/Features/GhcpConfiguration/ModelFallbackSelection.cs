namespace Ghcp.Features.GhcpConfiguration;

/// <summary>Per-family fallback selection (env > file > default) before the legacy catalog rule applies.</summary>
public sealed class ModelFallbackSelection
{
    public const string DefaultClaudeOpus = "claude-opus-5.5";

    public const string DefaultClaudeSonnet = "claude-sonnet-5.5";

    public const string DefaultClaudeHaiku = "claude-haiku-5.5";

    private const string LegacyClaudeSonnet = "claude-sonnet-5";

    private const string LegacyClaudeHaiku = "claude-haiku-4.5";

    public required Sourced<string?> ClaudeOpus { get; init; }

    public required Sourced<string?> ClaudeSonnet { get; init; }

    public required Sourced<string?> ClaudeHaiku { get; init; }

    public static ModelFallbackSelection CreateDefault() =>
        new()
        {
            ClaudeOpus = new(null, GhcpOptionSource.Default),
            ClaudeSonnet = new(null, GhcpOptionSource.Default),
            ClaudeHaiku = new(null, GhcpOptionSource.Default),
        };

    /// <summary>
    /// model-resolver.ts:31-52: a default is replaced by its legacy name when the catalog lacks the current
    /// default and holds the legacy one. Configured values are never rewritten.
    /// </summary>
    public ModelFallbackValues Resolve(IReadOnlySet<string>? knownModelIds) =>
        new(
            Choose(ClaudeOpus, DefaultClaudeOpus, legacy: null, knownModelIds),
            Choose(ClaudeSonnet, DefaultClaudeSonnet, LegacyClaudeSonnet, knownModelIds),
            Choose(ClaudeHaiku, DefaultClaudeHaiku, LegacyClaudeHaiku, knownModelIds));

    private static string Choose(
        Sourced<string?> selection,
        string current,
        string? legacy,
        IReadOnlySet<string>? knownModelIds)
    {
        if (selection.Value is { } configured)
        {
            return configured;
        }

        return legacy is not null
            && knownModelIds is not null
            && !knownModelIds.Contains(current)
            && knownModelIds.Contains(legacy)
            ? legacy
            : current;
    }
}
