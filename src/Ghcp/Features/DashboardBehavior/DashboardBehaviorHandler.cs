using Ghcp.Features.RequestActivity;
using Ghcp.Kernel.DashboardWire;

namespace Ghcp.Features.DashboardBehavior;

public sealed class DashboardBehaviorHandler
{
    private readonly RequestActivityStore _store;
    private readonly DashboardBehaviorInput _input;
    private readonly TimeProvider _timeProvider;

    public DashboardBehaviorHandler(
        RequestActivityStore store,
        DashboardBehaviorInput input,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(input);
        _store = store;
        _input = input;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public BehaviorResponse Build()
    {
        DashboardBehaviorLiveRouting live = _input.LiveModelRouting();
        RequestActivitySummary summary = _store.Summary();
        var overload = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string key in _input.OverloadFallbacks.Keys.Order(StringComparer.Ordinal))
        {
            overload[key] = _input.OverloadFallbacks[key];
        }

        List<BehaviorEffect> effects = RequestEffectCatalog.ResolveBehaviorEffects(summary.EffectCounts)
            .Select(static item => new BehaviorEffect
            {
                Id = item.Id,
                Category = item.Category,
                Label = item.Label,
                Count = item.Count,
            })
            .ToList();
        return new BehaviorResponse
        {
            SchemaVersion = DashboardEnvelope.CurrentSchemaVersion,
            GeneratedAt = DashboardEnvelope.FormatTimestamp(_timeProvider.GetUtcNow()),
            ModelRouting = new DashboardBehaviorModelRouting
            {
                Rewrites = _input.Rewrites
                    .Select(static pair => new DashboardBehaviorRewrite { From = pair.Key, To = pair.Value })
                    .ToList(),
                AutoCorrect = new DashboardBehaviorAutoCorrect { Enabled = live.AutoCorrectEnabled },
                Compact = new DashboardBehaviorCompact
                {
                    Enabled = _input.CompactEnabled,
                    SmallModel = _input.CompactSmallModel,
                },
                FamilyFallbacks = new DashboardBehaviorFamilyFallbackValues
                {
                    ClaudeOpus = live.FamilyFallbacks.ClaudeOpus,
                    ClaudeSonnet = live.FamilyFallbacks.ClaudeSonnet,
                    ClaudeHaiku = live.FamilyFallbacks.ClaudeHaiku,
                },
                OverloadFallbacks = overload,
            },
            Strategies = new DashboardBehaviorStrategies
            {
                Messages = ["native-messages", "responses-api", "chat-completions"],
                Responses = ["responses-passthrough", "responses-chat-completions"],
                ChatCompletions = ["chat-completions"],
            },
            ParameterHandling = new DashboardBehaviorParameterHandling
            {
                ResponsesFiltersReplaceDefault = _input.ResponsesFiltersReplaceDefault,
                ResponsesFilters = _input.ResponsesFilters,
                ResponsesOutputTokenFloor = _input.ResponsesOutputTokenFloor,
                ChatMaxCompletionTokenModels = _input.ChatMaxCompletionTokenModels,
            },
            ContextManagement = new DashboardBehaviorContextManagement
            {
                Enabled = _input.ContextManagementEnabled,
                Models = _input.ContextManagementModels,
                AutoCompactInput = _input.AutoCompactInput,
                DefaultCompactThreshold = _input.DefaultCompactThreshold,
            },
            ToolCompatibility = new DashboardBehaviorToolCompatibility
            {
                ResponsesChatCompletionsFallback = _input.ResponsesChatCompletionsFallback,
                FunctionApplyPatch = _input.FunctionApplyPatch,
                RemoteResponsesImageUrlsRejected = true,
                UnresolvableResponsesItemsFiltered = true,
            },
            Effects = effects,
        };
    }
}
