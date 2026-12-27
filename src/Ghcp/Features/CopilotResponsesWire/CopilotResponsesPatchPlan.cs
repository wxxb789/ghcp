using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.CopilotResponsesWire;

/// <summary>
/// The CopilotResponsesWire request op list (canonical-ir.md section 5, Goal 0008 order), its
/// effect list and upstream request headers, built from validated facts before any rewrite.
/// </summary>
public sealed partial class CopilotResponsesPatchPlan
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
        IReadOnlyList<string> effects,
        RequestFacts? patchFacts = null)
    {
        RequestOps = requestOps;
        Headers = headers;
        Effects = effects;
        PatchFacts = patchFacts;
    }

    public IReadOnlyList<JsonRewriteOp> RequestOps { get; }

    public IReadOnlyDictionary<string, string> Headers { get; }

    public IReadOnlyList<string> Effects { get; }

    public RequestFacts? PatchFacts { get; }

    public static CopilotResponsesPatchPlan Build(
        OpenAiResponsesRequestFacts facts,
        ModelResolutionResult resolution,
        ModelProfile profile,
        CopilotRequestContext clientContext,
        RequestPolicyOptions? policies = null)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(resolution);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(clientContext);
        policies ??= RequestPolicyOptions.Default;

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

        // Op 7b: compaction slicing (0011b), before the phase strip.
        if (policies.ResponsesApiAutoCompactInput)
        {
            AddCompactionOps(ops, AddEffect, facts.CompactionRemovedCount);
        }

        // Op 8: phase strip on input messages (no type or type:message).
        ops.Add(JsonRewriteOp.RemoveAtPath("input[*].phase", JsonPatchPredicate.ResponsesMessagePhase));
        int phaseCount = policies.ResponsesApiAutoCompactInput
            ? facts.PhaseCountAfterCompaction
            : facts.PhaseCount;
        if (phaseCount > 0)
        {
            AddEffect($"responses.phase_filtered:{phaseCount}");
        }

        // Op 8b: context management injection, then op 9: default + configured parameter filters.
        HashSet<string> effectiveRootKeys = EffectiveRootKeys(facts, resolution.Changed);
        bool contextManagementInjected = AddContextManagementOps(
            ops,
            AddEffect,
            policies,
            profile,
            resolution.ResolvedModel,
            effectiveRootKeys);
        HashSet<string> parameterFilters = AddParameterFilterOps(
            ops,
            AddEffect,
            policies,
            profile,
            resolution.ResolvedModel,
            effectiveRootKeys,
            contextManagementInjected);

        // Op 10: max_output_tokens floor.
        if (!parameterFilters.Contains("max_output_tokens"))
        {
            ops.Add(ClampOutputTokens);
            if (facts.MaxOutputTokens is { } requestedTokens && requestedTokens < 16)
            {
                AddEffect("responses.output_tokens_raised");
            }
        }

        // Op 11: stream:null removal (M365 rejects null).
        if (facts.StreamNull && !parameterFilters.Contains("stream"))
        {
            ops.Add(JsonRewriteOp.RemoveAtPath("stream"));
        }

        // Op 12: reasoning.effort clamp to the advertised list.
        if (!parameterFilters.Contains("reasoning")
            && facts.ReasoningEffort is { } effort
            && ClampEffort(effort, profile, out string? clamped))
        {
            ops.Add(JsonRewriteOp.SetAtPath("reasoning.effort", JsonRewriteValue.Text(clamped!)));
            AddEffect("responses.reasoning_effort_lowered");
        }

        CopilotRequestContext normalizedContext = SubagentMarker.Apply(clientContext, facts.Marker);
        bool hasVision = policies.ResponsesApiAutoCompactInput ? facts.VisionAfterCompaction : facts.Vision;
        Dictionary<string, string> headers = InitiatorResolution.BuildResponsesHeaders(
            normalizedContext,
            facts.HasAgentInitiator,
            hasVision);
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
        CopilotRequestContext clientContext,
        RequestPolicyOptions? policies = null)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(clientContext);
        policies ??= RequestPolicyOptions.Default;

        var ops = new List<JsonRewriteOp>(8);
        var effects = new List<string>();
        void AddEffect(string effect)
        {
            if (!effects.Contains(effect))
            {
                effects.Add(effect);
            }
        }

        // Compaction slicing runs before the phase strip, like the passthrough plan.
        if (policies.ResponsesApiAutoCompactInput)
        {
            AddCompactionOps(ops, AddEffect, facts.CompactionRemovedCount);
        }

        // Op 8: phase strip on input messages (no type or type:message).
        ops.Add(JsonRewriteOp.RemoveAtPath("input[*].phase", JsonPatchPredicate.ResponsesMessagePhase));
        int phaseCount = policies.ResponsesApiAutoCompactInput
            ? facts.PhaseCountAfterCompaction
            : facts.PhaseCount;
        if (phaseCount > 0)
        {
            AddEffect($"responses.phase_filtered:{phaseCount}");
        }

        bool contextManagementInjected = AddContextManagementOps(
            ops,
            AddEffect,
            policies,
            profile,
            facts.Model,
            facts.RootKeys);
        HashSet<string> parameterFilters = AddParameterFilterOps(
            ops,
            AddEffect,
            policies,
            profile,
            facts.Model,
            facts.RootKeys,
            contextManagementInjected);

        // Op 10: max_output_tokens floor.
        if (!parameterFilters.Contains("max_output_tokens"))
        {
            ops.Add(ClampOutputTokens);
            if (facts.MaxOutputTokens is { } requestedTokens && requestedTokens < 16)
            {
                AddEffect("responses.output_tokens_raised");
            }
        }

        // Op 11: stream:null removal (M365 rejects null).
        if (facts.StreamNull && !parameterFilters.Contains("stream"))
        {
            ops.Add(JsonRewriteOp.RemoveAtPath("stream"));
        }

        CopilotRequestContext normalizedContext = SubagentMarker.Apply(clientContext, facts.Marker);
        bool hasVision = policies.ResponsesApiAutoCompactInput ? facts.VisionAfterCompaction : facts.Vision;
        Dictionary<string, string> headers = InitiatorResolution.BuildResponsesHeaders(
            normalizedContext,
            facts.HasAgentInitiator,
            hasVision);
        return new CopilotResponsesPatchPlan(ops, headers, effects, facts.CompactionFacts);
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
