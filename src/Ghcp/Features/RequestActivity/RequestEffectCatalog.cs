using System.Collections.Frozen;

namespace Ghcp.Features.RequestActivity;

/// <summary>The 35 reference effect definitions in reference order, plus the tag/strategy mappings.</summary>
public static class RequestEffectCatalog
{
    public const string CompatibilityCategory = "Compatibility";

    public static IReadOnlyList<RequestEffectDefinition> All { get; } =
    [
        new("model.auto_correct", "Model routing", "Model ID auto-corrected"),
        new("model.config_rewrite", "Model routing", "Configured model rewrite applied"),
        new("model.compact_route", "Model routing", "Compact request routed to small model"),
        new("model.family_fallback", "Model routing", "Model family fallback resolved"),
        new("model.overload_fallback", "Recovery", "Overload fallback selected"),
        new("strategy.chat_completions", "Strategy", "Chat Completions strategy selected"),
        new("strategy.native_messages", "Strategy", "Native Messages strategy selected"),
        new("strategy.responses_passthrough", "Strategy", "Responses passthrough selected"),
        new("strategy.responses_chat_completions", "Strategy", "Responses translated through Chat Completions"),
        new("responses.chat_translation_lossy", "Translation", "Responses Chat compatibility adjustment"),
        new("strategy.responses_translation", "Strategy", "Messages translated through Responses"),
        new("strategy.chat_fallback", "Strategy", "Messages translated through Chat Completions"),
        new("chat.max_tokens_defaulted", "Parameters", "Chat output token limit defaulted"),
        new("chat.max_tokens_renamed", "Parameters", "max_tokens renamed for upstream compatibility"),
        new("messages.thinking_adapted", "Reasoning", "Classic thinking converted to adaptive thinking"),
        new("messages.thinking_blocks_filtered", "Reasoning", "Incompatible thinking blocks filtered"),
        new("messages.output_config_sanitized", "Output", "Messages output_config corrected"),
        new("messages.output_format_reduced", "Output", "Messages output format reduced to upstream shape"),
        new("messages.sampling_filtered", "Parameters", "Exclusive sampling parameter filtered"),
        new("messages.cache_control_sanitized", "Parameters", "Cache control metadata sanitized"),
        new("messages.output_tokens_lowered", "Output", "Messages output token limit lowered"),
        new("responses.function_apply_patch", "Tools", "apply_patch converted to a function tool"),
        new("responses.function_schema_normalized", "Tools", "Function tool schema normalized"),
        new("responses.store_disabled", "Input", "Responses persistence disabled"),
        new("responses.input_items_filtered", "Input", "Unresolvable input items filtered"),
        new("responses.phase_filtered", "Input", "Unsupported message phase filtered"),
        new("responses.input_compacted", "Context", "Input trimmed to latest compaction item"),
        new("responses.context_management", "Context", "Context management injected"),
        new("responses.parameter_filter", "Parameters", "Unsupported Responses parameters filtered"),
        new("responses.output_tokens_raised", "Output", "Responses output token floor applied"),
        new("responses.reasoning_effort_lowered", "Reasoning", "Reasoning effort lowered to advertised support"),
        new("recovery.queued", "Recovery", "Request waited in the upstream queue"),
        new("recovery.retry", "Recovery", "Upstream request retried"),
        new("recovery.cooldown", "Recovery", "Capacity cooldown applied"),
        new("recovery.budget_exhausted", "Recovery", "Recovery budget exhausted"),
    ];

    private static readonly FrozenDictionary<string, RequestEffectDefinition> ById =
        All.ToFrozenDictionary(static definition => definition.Id, StringComparer.Ordinal);

    private static readonly FrozenSet<string> CatalogIds =
        All.Select(static definition => definition.Id).ToFrozenSet(StringComparer.Ordinal);

    public static bool TryGetDefinition(string id, out RequestEffectDefinition definition) =>
        ById.TryGetValue(id, out definition!);

    public static bool IsCatalogId(string id) => CatalogIds.Contains(id);

    public static string? EffectForModelTransform(string tag) => tag switch
    {
        "AUTO_CORRECT" => "model.auto_correct",
        "CONFIG_REWRITE" => "model.config_rewrite",
        "COMPACT" => "model.compact_route",
        "MODEL_RESOLVE" => "model.family_fallback",
        "OVERLOAD_FALLBACK" => "model.overload_fallback",
        _ => null,
    };

    public static string? EffectForStrategy(string protocol, string strategy)
    {
        if (protocol == "anthropic-messages")
        {
            if (strategy == "native-messages")
            {
                return "strategy.native_messages";
            }

            if (strategy == "responses-api")
            {
                return "strategy.responses_translation";
            }

            if (strategy == "chat-completions")
            {
                return "strategy.chat_fallback";
            }
        }

        if (protocol == "responses" && strategy == "responses-passthrough")
        {
            return "strategy.responses_passthrough";
        }

        if (protocol == "responses" && strategy == "responses-chat-completions")
        {
            return "strategy.responses_chat_completions";
        }

        if (protocol == "openai-chat" && strategy == "chat-completions")
        {
            return "strategy.chat_completions";
        }

        return null;
    }

    /// <summary>
    /// The Dashboard behavior effect list: the 35 catalogue entries in reference order with live
    /// counts, followed by observed dynamic IDs sorted ordinal under the Compatibility category.
    /// </summary>
    public static IReadOnlyList<(string Id, string Category, string Label, int Count)> ResolveBehaviorEffects(
        IReadOnlyDictionary<string, int> counts)
    {
        var result = new List<(string Id, string Category, string Label, int Count)>(All.Count + counts.Count);
        foreach (RequestEffectDefinition definition in All)
        {
            result.Add((definition.Id, definition.Category, definition.Label,
                counts.TryGetValue(definition.Id, out int count) ? count : 0));
        }

        string[] dynamic = [.. counts.Keys
            .Where(id => !CatalogIds.Contains(id) && counts[id] > 0)
            .Order(StringComparer.Ordinal)];
        foreach (string id in dynamic)
        {
            result.Add((id, CompatibilityCategory, id, counts[id]));
        }

        return result;
    }
}
