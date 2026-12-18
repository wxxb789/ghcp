using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Kernel.JsonRewrite;

namespace Ghcp.Features.CopilotMessagesWire;

/// <summary>
/// The CopilotMessagesWire request op list (canonical-ir.md section 5), its effect list, warning
/// values and upstream request headers, built from the validated request facts before any rewrite.
/// </summary>
public sealed class CopilotMessagesPatchPlan
{
    private static readonly string[] EffortRank = ["low", "medium", "high", "xhigh", "max"];

    private static readonly string[] CacheControlKeys = ["type"];

    private static readonly string LegacyOutputFormatKey = AnthropicMessagesRequestValidator.LegacyOutputFormatKey;

    private static readonly JsonRewriteOp RenameLegacyOutputFormat =
        JsonRewriteOp.RenameKey(LegacyOutputFormatKey, "output_config");

    private static readonly JsonRewriteOp RemoveLegacyOutputFormat =
        JsonRewriteOp.RemoveAtPath(LegacyOutputFormatKey);

    private static readonly JsonRewriteOp RemoveLegacyOutputFormatWhenCurrent =
        JsonRewriteOp.RemoveAtPath(LegacyOutputFormatKey, JsonPatchPredicate.CurrentSpellingPresent);

    private static readonly JsonRewriteOp ReplaceOutputConfigFromLegacy =
        JsonRewriteOp.ReplaceSubtree("output_config", JsonSubtreeProducer.MessagesOutputFormatToOutputConfig);

    private static readonly JsonRewriteOp[] MarkerOps =
    [
        JsonRewriteOp.RewriteString("system", JsonStringTransform.SubagentMarkerStrip),
        JsonRewriteOp.RewriteString("system[*].text", JsonStringTransform.SubagentMarkerStrip),
        JsonRewriteOp.RewriteString("messages[*].content", JsonStringTransform.SubagentMarkerStrip),
        JsonRewriteOp.RewriteString("messages[*].content[*].text", JsonStringTransform.SubagentMarkerStrip),
        JsonRewriteOp.RemoveArrayElementsWhere("system", JsonPatchPredicate.SubagentMarkerEmptied),
        JsonRewriteOp.RemoveArrayElementsWhere("messages[*].content", JsonPatchPredicate.SubagentMarkerEmptied),
        JsonRewriteOp.RemoveArrayElementsWhere("messages", JsonPatchPredicate.SubagentMarkerEmptied),
        JsonRewriteOp.RemoveAtPath("system", JsonPatchPredicate.SubagentMarkerEmptied),
    ];

    private static readonly JsonRewriteOp ReplaceThinking =
        JsonRewriteOp.ReplaceSubtree("thinking", JsonSubtreeProducer.MessagesThinkingToAdaptive);

    private static readonly JsonRewriteOp RemovePlaceholderThinking =
        JsonRewriteOp.RemoveArrayElementsWhere("messages[*].content", JsonPatchPredicate.MessagesPlaceholderThinking);

    private static readonly JsonRewriteOp RemoveOutputConfig = JsonRewriteOp.RemoveAtPath("output_config");

    private static readonly JsonRewriteOp RemoveOutputConfigEffort =
        JsonRewriteOp.RemoveAtPath("output_config.effort");

    private static readonly JsonRewriteOp RemoveOutputFormatName =
        JsonRewriteOp.RemoveAtPath("output_config.format.name");

    private static readonly JsonRewriteOp RemoveTopP = JsonRewriteOp.RemoveAtPath("top_p");

    private static readonly JsonRewriteOp[] CacheControlOps =
    [
        JsonRewriteOp.ProjectObject("system[*].cache_control", CacheControlKeys, JsonPatchPredicate.MessagesCacheControlExtraKeys),
        JsonRewriteOp.ProjectObject("messages[*].cache_control", CacheControlKeys, JsonPatchPredicate.MessagesCacheControlExtraKeys),
        JsonRewriteOp.ProjectObject("messages[*].content[*].cache_control", CacheControlKeys, JsonPatchPredicate.MessagesCacheControlExtraKeys),
        JsonRewriteOp.ProjectObject("tools[*].cache_control", CacheControlKeys, JsonPatchPredicate.MessagesCacheControlExtraKeys),
    ];

    private static readonly JsonRewriteOp RemoveCitations = JsonRewriteOp.RemoveAtPath("citations");

    private static readonly JsonRewriteOp ReplaceSearchResultFlatten =
        JsonRewriteOp.ReplaceSubtree("messages[*].content[*].content", JsonSubtreeProducer.MessagesSearchResultFlatten);

    private CopilotMessagesPatchPlan(
        IReadOnlyList<JsonRewriteOp> requestOps,
        IReadOnlyDictionary<string, string> headers,
        IReadOnlyList<string> effects,
        double? samplingTemperature,
        double? samplingTopP,
        double? clampedMaxTokensRequested,
        double? clampedMaxTokensLimit)
    {
        RequestOps = requestOps;
        Headers = headers;
        Effects = effects;
        SamplingTemperature = samplingTemperature;
        SamplingTopP = samplingTopP;
        ClampedMaxTokensRequested = clampedMaxTokensRequested;
        ClampedMaxTokensLimit = clampedMaxTokensLimit;
    }

    public IReadOnlyList<JsonRewriteOp> RequestOps { get; }

    public IReadOnlyDictionary<string, string> Headers { get; }

    public IReadOnlyList<string> Effects { get; }

    public double? SamplingTemperature { get; }

    public double? SamplingTopP { get; }

    public double? ClampedMaxTokensRequested { get; }

    public double? ClampedMaxTokensLimit { get; }

    public static CopilotMessagesPatchPlan Build(
        AnthropicMessagesRequestFacts facts,
        ModelResolutionResult resolution,
        ModelProfile profile,
        CopilotRequestContext clientContext,
        string? anthropicBetaHeader)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(resolution);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(clientContext);

        var ops = new List<JsonRewriteOp>(32);
        List<string>? effects = null;
        void AddEffect(string effect)
        {
            effects ??= [];
            if (!effects.Contains(effect))
            {
                effects.Add(effect);
            }
        }

        // Op 0: legacy output_format upgrade.
        if (facts.OutputFormatPresent)
        {
            if (facts.OutputFormatNull)
            {
                ops.Add(RemoveLegacyOutputFormat);
                AddEffect("lossy_field_ignored:" + LegacyOutputFormatKey);
            }
            else
            {
                AddEffect("deprecated_field_upgraded:" + LegacyOutputFormatKey);
                if (facts.OutputConfigPresent)
                {
                    if (facts.OutputConfigFormatPresent)
                    {
                        ops.Add(RemoveLegacyOutputFormatWhenCurrent);
                    }
                    else
                    {
                        ops.Add(ReplaceOutputConfigFromLegacy);
                        ops.Add(RemoveLegacyOutputFormat);
                    }
                }
                else
                {
                    ops.Add(RenameLegacyOutputFormat);
                    ops.Add(ReplaceOutputConfigFromLegacy);
                    ops.Add(RemoveLegacyOutputFormat);
                }
            }
        }

        // Op 0a: resolved model write-back.
        if (resolution.Changed)
        {
            ops.Add(JsonRewriteOp.SetAtPath("model", JsonRewriteValue.Text(resolution.ResolvedModel)));
        }

        // Op 1: marker strip and emptied removal.
        ops.AddRange(MarkerOps);

        // Op 2: adaptive thinking.
        bool configExists = facts.EffectiveOutputConfigPresent;
        bool formatPresent = facts.EffectiveFormatPresent;
        bool effortKeyPresent = facts.EffortPresent;
        string? effortValue = facts.EffortNull ? null : facts.Effort;
        if (facts.ThinkingEnabled && profile.SupportsAdaptiveThinking)
        {
            ops.Add(ReplaceThinking);
            AddEffect("messages.thinking_adapted");
            if (effortValue is null && profile.SupportsOutputConfig)
            {
                string derived = facts.ThinkingBudgetTokens >= 24000
                    ? "high"
                    : facts.ThinkingBudgetTokens >= 8000
                        ? "medium"
                        : "low";
                ops.Add(JsonRewriteOp.SetAtPath("output_config.effort", JsonRewriteValue.Text(derived)));
                configExists = true;
                effortKeyPresent = true;
                effortValue = derived;
            }
        }

        // Op 3: placeholder thinking filter.
        ops.Add(RemovePlaceholderThinking);
        if (facts.ThinkingRemovedCount > 0)
        {
            AddEffect($"messages.thinking_blocks_filtered:{facts.ThinkingRemovedCount}");
        }

        // Op 4: output_config sanitize and format reduction.
        bool sanitized = false;
        if (!profile.SupportsOutputConfig)
        {
            if (configExists)
            {
                ops.Add(RemoveOutputConfig);
                sanitized = true;
                configExists = false;
                formatPresent = false;
            }
        }
        else if (configExists)
        {
            if (effortValue is null)
            {
                if (formatPresent)
                {
                    if (effortKeyPresent)
                    {
                        ops.Add(RemoveOutputConfigEffort);
                        sanitized = true;
                    }
                }
                else
                {
                    ops.Add(RemoveOutputConfig);
                    sanitized = true;
                    configExists = false;
                }
            }
            else
            {
                string? normalized = ClampEffort(effortValue, profile.ReasoningEffort);
                if (normalized is not null && !string.Equals(normalized, effortValue, StringComparison.Ordinal))
                {
                    ops.Add(JsonRewriteOp.SetAtPath("output_config.effort", JsonRewriteValue.Text(normalized)));
                    sanitized = true;
                    effortValue = normalized;
                }
            }
        }

        if (sanitized)
        {
            AddEffect("messages.output_config_sanitized");
        }

        if (configExists && formatPresent && facts.FormatNamePresent)
        {
            ops.Add(RemoveOutputFormatName);
            AddEffect("messages.output_format_reduced");
        }

        // Op 5: exclusive sampling parameters.
        double? samplingTemperature = null;
        double? samplingTopP = null;
        if (facts.TemperaturePresent && facts.TopPPresent)
        {
            ops.Add(RemoveTopP);
            AddEffect("messages.sampling_filtered");
            samplingTemperature = facts.Temperature;
            samplingTopP = facts.TopP;
        }

        // Op 6: cache_control projection.
        ops.AddRange(CacheControlOps);
        if (facts.CacheControlSanitizedCount > 0)
        {
            AddEffect($"messages.cache_control_sanitized:{facts.CacheControlSanitizedCount}");
        }

        // Op 7: output token clamp.
        double? clampedRequested = null;
        double? clampedLimit = null;
        if (profile.MaxOutputTokens is { } limit)
        {
            ops.Add(JsonRewriteOp.ClampNumber("max_tokens", maximum: limit));
            if (facts.MaxTokens > limit)
            {
                AddEffect("messages.output_tokens_lowered");
                clampedRequested = facts.MaxTokens;
                clampedLimit = limit;
            }
        }

        // Op 8: native sanitizer (citations strip and mixed search_result flatten).
        if (facts.CitationsPresent)
        {
            ops.Add(RemoveCitations);
            AddEffect("lossy_field_ignored:citations");
        }

        ops.Add(ReplaceSearchResultFlatten);
        if (facts.SearchResultFlattenedCount > 0)
        {
            AddEffect($"lossy_search_result_flattened:{facts.SearchResultFlattenedCount}");
        }

        CopilotRequestContext normalizedContext = SubagentMarker.Apply(clientContext, facts.Marker);
        Dictionary<string, string> headers = InitiatorResolution.BuildMessagesHeaders(normalizedContext, anthropicBetaHeader);
        return new CopilotMessagesPatchPlan(
            ops,
            headers,
            (IReadOnlyList<string>?)effects ?? Array.Empty<string>(),
            samplingTemperature,
            samplingTopP,
            clampedRequested,
            clampedLimit);
    }

    private static string? ClampEffort(string effort, IReadOnlyList<string> advertised)
    {
        var supported = new List<string>(advertised.Count);
        foreach (string candidate in advertised)
        {
            if (Array.IndexOf(EffortRank, candidate) >= 0)
            {
                supported.Add(candidate);
            }
        }

        if (supported.Count == 0)
        {
            return null;
        }

        if (supported.Contains(effort, StringComparer.Ordinal))
        {
            return effort;
        }

        string highest = supported[0];
        for (int index = 1; index < supported.Count; index++)
        {
            if (Array.IndexOf(EffortRank, supported[index]) > Array.IndexOf(EffortRank, highest))
            {
                highest = supported[index];
            }
        }

        return highest;
    }
}
