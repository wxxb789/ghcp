using System.Text.Json;
using Ghcp.Features.ModelCatalog;

namespace Ghcp.Features.M365Target;

/// <summary>The static verified Messages catalog and the exact M365 Claude family fallback map.</summary>
public static class M365CatalogFallbacks
{
    public const long ContextWindowTokens = 1_000_000;

    private const string VerifiedJson =
        """
        {"data":[
          {"id":"claude-opus-5.5","name":"Claude Opus 5.5","publisher":"anthropic","supported_endpoints":["/v1/messages"],"capabilities":{"limits":{"max_context_window_tokens":1000000}}},
          {"id":"claude-opus-5","name":"Claude Opus 5","publisher":"anthropic","supported_endpoints":["/v1/messages"]},
          {"id":"claude-sonnet-5.5","name":"Claude Sonnet 5.5","publisher":"anthropic","supported_endpoints":["/v1/messages"],"capabilities":{"limits":{"max_context_window_tokens":1000000}}},
          {"id":"claude-sonnet-5","name":"Claude Sonnet 5","publisher":"anthropic","supported_endpoints":["/v1/messages"]},
          {"id":"claude-haiku-5.5","name":"Claude Haiku 5.5","publisher":"anthropic","supported_endpoints":["/v1/messages"],"capabilities":{"limits":{"max_context_window_tokens":1000000}}}
        ]}
        """;

    private static readonly List<CopilotModel> Verified = LoadVerified();

    public static IReadOnlyList<CopilotModel> Models => Verified;

    public static bool TryResolve(string modelId, out string mapped)
    {
        if (modelId.StartsWith("claude-opus-", StringComparison.Ordinal))
        {
            mapped = "claude-opus-5.5";
            return true;
        }

        if (modelId.StartsWith("claude-sonnet-", StringComparison.Ordinal))
        {
            mapped = "claude-sonnet-5.5";
            return true;
        }

        if (modelId.StartsWith("claude-haiku-", StringComparison.Ordinal))
        {
            mapped = "claude-haiku-5.5";
            return true;
        }

        mapped = string.Empty;
        return false;
    }

    private static List<CopilotModel> LoadVerified()
    {
        using JsonDocument document = JsonDocument.Parse(VerifiedJson);
        return M365Catalog.Normalize(document.RootElement);
    }
}
