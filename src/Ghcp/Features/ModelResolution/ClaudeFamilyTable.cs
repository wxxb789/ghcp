using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.Features.ModelResolution;

/// <summary>
/// The single table-driven Claude family seam (ghc-proxy `model-resolver.ts:75-80`, same row order).
/// No other product code tests a Claude family prefix.
/// </summary>
public static class ClaudeFamilyTable
{
    public static readonly (string Prefix, ClaudeFamily Family)[] Rows =
    [
        ("claude-opus-", ClaudeFamily.Opus),
        ("claude-sonnet-", ClaudeFamily.Sonnet),
        ("claude-haiku-", ClaudeFamily.Haiku),
    ];

    public static bool TryResolve(string modelId, out ClaudeFamily family)
    {
        foreach ((string prefix, ClaudeFamily rowFamily) in Rows)
        {
            if (modelId.StartsWith(prefix, StringComparison.Ordinal))
            {
                family = rowFamily;
                return true;
            }
        }

        family = default;
        return false;
    }

    public static string DefaultFor(ClaudeFamily family, ModelFallbackValues values) =>
        family switch
        {
            ClaudeFamily.Opus => values.ClaudeOpus,
            ClaudeFamily.Sonnet => values.ClaudeSonnet,
            ClaudeFamily.Haiku => values.ClaudeHaiku,
            _ => throw new ArgumentOutOfRangeException(nameof(family)),
        };
}
