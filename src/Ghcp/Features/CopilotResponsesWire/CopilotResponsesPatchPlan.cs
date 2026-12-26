using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// The CopilotResponsesWire request op list (canonical-ir.md section 5, Goal 0008 order), its
/// effect list and upstream request headers, built from validated facts before any rewrite.
/// </summary>
public sealed class CopilotResponsesPatchPlan
{
    public const string RemoteImageMessage =
        "The selected Copilot endpoint does not support external image URLs on the Responses API. Use file_id or data URL image input instead.";

    public const string PromptRejectedMessage = "The prompt field is not supported by the Responses API.";

    private static readonly string[] EffortRank = ["low", "medium", "high", "xhigh", "max"];

    private static readonly JsonRewriteOp NormalizeTools = JsonRewriteOp.ReplaceSubtree(
        "tools[*]",
        JsonSubtreeProducer.ResponsesToolNormalize,
        JsonPatchPredicate.ResponsesToolNeedsNormalization);

    private static readonly JsonRewriteOp ClampOutputTokens =
        JsonRewriteOp.ClampNumber("max_output_tokens", minimum: 16);

    private CopilotResponsesPatchPlan(
        IReadOnlyList<JsonRewriteOp> requestOps,
        IReadOnlyDictionary<string, string> headers,
        IReadOnlyList<string> effects)
    {
        RequestOps = requestOps;
        Headers = headers;
        Effects = effects;
    }

    public IReadOnlyList<JsonRewriteOp> RequestOps { get; }

    public IReadOnlyDictionary<string, string> Headers { get; }

    public IReadOnlyList<string> Effects { get; }

    public static CopilotResponsesPatchPlan Build(
        OpenAiResponsesRequestFacts facts,
        ModelResolutionResult resolution,
        ModelProfile profile,
        CopilotRequestContext clientContext)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(resolution);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(clientContext);

        var ops = new List<JsonRewriteOp>(32);
        var effects = new List<string>();
        void AddEffect(string effect)
        {
            if (!effects.Contains(effect))
            {
                effects.Add(effect);
            }
        }

        // Op 0: legacy deprecated fields (decision 15; delta deprecated-dropped / legacy-upgrade).
        AddLegacyOps(facts, ops, AddEffect);

        // Op 1: subagent marker strip (typed messages only; untyped items are not scanned).
        AddMarkerOps(facts, ops);

        // Op 2: resolved model write-back.
        if (resolution.Changed)
        {
            ops.Add(JsonRewriteOp.SetAtPath("model", JsonRewriteValue.Text(resolution.ResolvedModel)));
        }

        // Op 3: tool normalization (apply_patch shim, annotation strip, strict null omission).
        if (facts.ApplyPatchCount > 0 || facts.FunctionSchemaNormalizedCount > 0)
        {
            ops.Add(NormalizeTools);
        }

        if (facts.ApplyPatchCount > 0)
        {
            AddEffect($"responses.function_apply_patch:{facts.ApplyPatchCount}");
        }

        if (facts.FunctionSchemaNormalizedCount > 0)
        {
            AddEffect($"responses.function_schema_normalized:{facts.FunctionSchemaNormalizedCount}");
        }

        // Op 4: store is always false (Copilot rejects store:true).
        ops.Add(JsonRewriteOp.SetAtPath("store", JsonRewriteValue.Boolean(false)));
        if (facts.StoreChanged)
        {
            AddEffect("responses.store_disabled");
        }

        // Op 5: drop unresolvable input items (item_reference, orphan function_call_output).
        if (facts.InputItemFilteredCount > 0)
        {
            ops.Add(JsonRewriteOp.RemoveArrayElementsWhere("input", JsonPatchPredicate.ResponsesUnresolvableItem));
            AddEffect($"responses.input_items_filtered:{facts.InputItemFilteredCount}");
        }

        // Op 6: remote image URL rejection (after the item filter, before model decisions).
        if (facts.RemoteImageHit)
        {
            throw new ProxyErrorException(new ProxyError(
                ProxyErrorKind.InvalidRequest,
                400,
                RemoteImageMessage,
                Param: "input",
                Code: "unsupported_input_image_remote_url"));
        }

        // Op 7 is the model decision (runner raises the selector's rejection after Build).

        // Reserved slots for Goal 0011: compaction before op 8, context management between 8 and 9,
        // configurable parameter filters with op 9.

        // Op 8: phase strip on input messages (no type or type:message).
        ops.Add(JsonRewriteOp.RemoveAtPath("input[*].phase", JsonPatchPredicate.ResponsesMessagePhase));
        if (facts.PhaseCount > 0)
        {
            AddEffect($"responses.phase_filtered:{facts.PhaseCount}");
        }

        // Op 9: default reasoning parameter filter.
        if (profile.IsReasoningModel)
        {
            int filtered = 0;
            if (facts.TemperaturePresent)
            {
                ops.Add(JsonRewriteOp.RemoveAtPath("temperature"));
                filtered++;
            }

            if (facts.TopPPresent)
            {
                ops.Add(JsonRewriteOp.RemoveAtPath("top_p"));
                filtered++;
            }

            if (filtered > 0)
            {
                AddEffect($"responses.parameter_filter:{filtered}");
            }
        }

        // Op 10: max_output_tokens floor.
        ops.Add(ClampOutputTokens);
        if (facts.MaxOutputTokens is { } requestedTokens && requestedTokens < 16)
        {
            AddEffect("responses.output_tokens_raised");
        }

        // Op 11: stream:null removal (M365 rejects null).
        if (facts.StreamNull)
        {
            ops.Add(JsonRewriteOp.RemoveAtPath("stream"));
        }

        // Op 12: reasoning.effort clamp to the advertised list.
        if (facts.ReasoningEffort is { } effort
            && ClampEffort(effort, profile, out string? clamped))
        {
            ops.Add(JsonRewriteOp.SetAtPath("reasoning.effort", JsonRewriteValue.Text(clamped!)));
            AddEffect("responses.reasoning_effort_lowered");
        }

        CopilotRequestContext normalizedContext = SubagentMarker.Apply(clientContext, facts.Marker);
        Dictionary<string, string> headers = InitiatorResolution.BuildResponsesHeaders(
            normalizedContext,
            facts.HasAgentInitiator,
            facts.Vision);
        return new CopilotResponsesPatchPlan(ops, headers, effects);
    }

    /// <summary>
    /// `/responses/input_tokens`: op 0, the marker strip and `store:false`, nothing else (no model
    /// resolution, no filters, no item policy). Headers belong to the resource-handler profile.
    /// </summary>
    public static CopilotResponsesPatchPlan BuildInputTokens(OpenAiResponsesRequestFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        var ops = new List<JsonRewriteOp>(16);
        var effects = new List<string>();
        void AddEffect(string effect)
        {
            if (!effects.Contains(effect))
            {
                effects.Add(effect);
            }
        }

        AddLegacyOps(facts, ops, AddEffect);
        AddMarkerOps(facts, ops);
        ops.Add(JsonRewriteOp.SetAtPath("store", JsonRewriteValue.Boolean(false)));
        return new CopilotResponsesPatchPlan(
            ops,
            new Dictionary<string, string>(StringComparer.Ordinal),
            effects);
    }

    /// <summary>
    /// The translated Messages -&gt; Responses cell. The encoder already wrote the translator's shape
    /// and clamped the reasoning effort, so only the shaping the reference's
    /// <c>shapeResponsesUpstreamPayload</c> applies to every Responses dispatch runs here: op 8
    /// (phase strip), op 9 (default reasoning parameter filter), op 10 (output-token floor) and
    /// op 11 (<c>stream:null</c> removal). The passthrough-only ops 0-7 and the passthrough effort
    /// clamp (op 12) never run.
    /// </summary>
    public static CopilotResponsesPatchPlan BuildTranslated(
        CopilotResponsesTranslatedFacts facts,
        ModelProfile profile,
        CopilotRequestContext clientContext)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(clientContext);

        var ops = new List<JsonRewriteOp>(8);
        var effects = new List<string>();
        void AddEffect(string effect)
        {
            if (!effects.Contains(effect))
            {
                effects.Add(effect);
            }
        }

        // Op 8: phase strip on input messages (no type or type:message).
        ops.Add(JsonRewriteOp.RemoveAtPath("input[*].phase", JsonPatchPredicate.ResponsesMessagePhase));
        if (facts.PhaseCount > 0)
        {
            AddEffect($"responses.phase_filtered:{facts.PhaseCount}");
        }

        // Op 9: default reasoning parameter filter. Presence is key presence: the encoder writes
        // temperature/top_p as null, and the reference deletes on `key in payload`.
        if (profile.IsReasoningModel)
        {
            int filtered = 0;
            if (facts.TemperaturePresent)
            {
                ops.Add(JsonRewriteOp.RemoveAtPath("temperature"));
                filtered++;
            }

            if (facts.TopPPresent)
            {
                ops.Add(JsonRewriteOp.RemoveAtPath("top_p"));
                filtered++;
            }

            if (filtered > 0)
            {
                AddEffect($"responses.parameter_filter:{filtered}");
            }
        }

        // Op 10: max_output_tokens floor.
        ops.Add(ClampOutputTokens);
        if (facts.MaxOutputTokens is { } requestedTokens && requestedTokens < 16)
        {
            AddEffect("responses.output_tokens_raised");
        }

        // Op 11: stream:null removal (M365 rejects null).
        if (facts.StreamNull)
        {
            ops.Add(JsonRewriteOp.RemoveAtPath("stream"));
        }

        CopilotRequestContext normalizedContext = SubagentMarker.Apply(clientContext, facts.Marker);
        Dictionary<string, string> headers = InitiatorResolution.BuildResponsesHeaders(
            normalizedContext,
            facts.HasAgentInitiator,
            facts.Vision);
        return new CopilotResponsesPatchPlan(ops, headers, effects);
    }

    private static void AddLegacyOps(
        OpenAiResponsesRequestFacts facts,
        List<JsonRewriteOp> ops,
        Action<string> addEffect)
    {
        if (facts.PromptNonNull)
        {
            throw new ProxyErrorException(new ProxyError(
                ProxyErrorKind.InvalidRequest,
                400,
                PromptRejectedMessage,
                Param: "prompt"));
        }

        if (facts.McpConnectorIndex >= 0)
        {
            throw new ProxyErrorException(new ProxyError(
                ProxyErrorKind.InvalidRequest,
                400,
                "The connector_id field is not supported by the Responses API.",
                Param: $"tools[{facts.McpConnectorIndex}].connector_id"));
        }

        if (facts.GenerateSummaryPresent)
        {
            addEffect("deprecated_field_upgraded:reasoning.generate_summary");
            if (facts.SummaryNonNull)
            {
                ops.Add(JsonRewriteOp.RemoveAtPath("reasoning.generate_summary"));
            }
            else
            {
                ops.Add(JsonRewriteOp.RenameKey("reasoning.generate_summary", "summary"));
            }
        }

        if (facts.PromptCacheRetentionPresent)
        {
            ops.Add(JsonRewriteOp.RemoveAtPath("prompt_cache_retention"));
            addEffect("lossy_field_ignored:prompt_cache_retention");
        }

        if (facts.PromptPropertyPresent && !facts.PromptNonNull)
        {
            ops.Add(JsonRewriteOp.RemoveAtPath("prompt"));
        }
    }

    private static void AddMarkerOps(OpenAiResponsesRequestFacts facts, List<JsonRewriteOp> ops)
    {
        ops.Add(JsonRewriteOp.RewriteString("instructions", JsonStringTransform.SubagentMarkerStrip));
        ops.Add(JsonRewriteOp.RewriteString("input", JsonStringTransform.SubagentMarkerStrip));
        ops.Add(JsonRewriteOp.RewriteString(
            "input[*].content",
            JsonStringTransform.SubagentMarkerStrip,
            JsonPatchPredicate.ResponsesMarkerString));
        ops.Add(JsonRewriteOp.RewriteString(
            "input[*].content[*].text",
            JsonStringTransform.SubagentMarkerStrip,
            JsonPatchPredicate.ResponsesMarkerString));

        if (facts.InstructionsEmptied)
        {
            ops.Add(JsonRewriteOp.RemoveAtPath("instructions"));
        }

        if (facts.InputStringEmptied)
        {
            ops.Add(JsonRewriteOp.SetAtPath("input", JsonRewriteValue.Null));
        }

        // Content parts first: the DOM engine must not shift input item indices before the item
        // removal below consumes its original-index facts marks.
        ops.Add(JsonRewriteOp.RemoveArrayElementsWhere("input[*].content", JsonPatchPredicate.SubagentMarkerEmptied));
        ops.Add(JsonRewriteOp.RemoveArrayElementsWhere("input", JsonPatchPredicate.SubagentMarkerEmptied));
    }

    internal static bool ClampEffort(string effort, ModelProfile profile, out string? clamped)
    {
        clamped = null;
        IReadOnlyList<string> advertised = profile.ReasoningEffort;
        if (effort is "none" or "minimal")
        {
            if (CopilotModelQuirks.RejectsUnrankedEffort(profile.ModelId, effort)
                && !advertised.Contains(effort, StringComparer.Ordinal))
            {
                string? lowest = LowestRanked(advertised);
                if (lowest is not null)
                {
                    clamped = lowest;
                    return true;
                }
            }

            return false;
        }

        List<string> ranked = [];
        foreach (string candidate in advertised)
        {
            if (Array.IndexOf(EffortRank, candidate) >= 0)
            {
                ranked.Add(candidate);
            }
        }

        if (ranked.Count == 0 || ranked.Contains(effort, StringComparer.Ordinal))
        {
            return false;
        }

        string highest = ranked[0];
        for (int index = 1; index < ranked.Count; index++)
        {
            if (Array.IndexOf(EffortRank, ranked[index]) > Array.IndexOf(EffortRank, highest))
            {
                highest = ranked[index];
            }
        }

        if (string.Equals(highest, effort, StringComparison.Ordinal))
        {
            return false;
        }

        clamped = highest;
        return true;
    }

    private static string? LowestRanked(IReadOnlyList<string> advertised)
    {
        string? lowest = null;
        foreach (string candidate in advertised)
        {
            if (Array.IndexOf(EffortRank, candidate) < 0)
            {
                continue;
            }

            if (lowest is null || Array.IndexOf(EffortRank, candidate) < Array.IndexOf(EffortRank, lowest))
            {
                lowest = candidate;
            }
        }

        return lowest;
    }
}
