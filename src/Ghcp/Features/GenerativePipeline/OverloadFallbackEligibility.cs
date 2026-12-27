using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.GenerativePipeline;

internal static class OverloadFallbackEligibility
{
    public static string? Rejection(OpenAiChatRequestFacts request, ModelProfile target) =>
        CheckCapabilities(
            target,
            tools: request.EffectiveToolCount > 0,
            parallelTools: request.ParallelToolCalls,
            stream: request.StreamTrue,
            vision: request.FallbackVision,
            reasoning: request.ReasoningEffortRequested,
            thinking: request.ThinkingBudgetValue > 0)
        ?? CheckStructuredOutput(request.StructuredOutputRequested, target);

    /// <summary>
    /// A translated Chat source selects its target on the same wire with the same options; the
    /// endpoint-agnostic passthrough eligibility above must not become a cross-wire translated hop.
    /// </summary>
    public static string? Rejection(
        OpenAiChatRequestFacts request,
        ModelProfile target,
        WireSelectionOptions options,
        UpstreamWire sourceWire)
    {
        var selection = WireSelector.Select(ClientProtocol.OpenAiChat, request.GenericFacts, target, options);
        if (selection.Rejection is not null || selection.Decision.Wire != sourceWire)
        {
            return "cross-wire-pending";
        }

        return CheckCapabilities(
                target,
                tools: request.EffectiveToolCount > 0,
                parallelTools: request.ParallelToolCalls,
                stream: request.StreamTrue,
                vision: request.FallbackVision,
                reasoning: request.ReasoningEffortRequested,
                thinking: request.ThinkingBudgetValue > 0)
            ?? CheckStructuredOutput(request.StructuredOutputRequested, target);
    }

    public static string? Rejection(AnthropicMessagesRequestFacts request, ModelProfile target) =>
        Rejection(request, target, UpstreamWire.CopilotMessages);

    public static string? Rejection(
        AnthropicMessagesRequestFacts request,
        ModelProfile target,
        UpstreamWire sourceWire)
    {
        if (ModelResolver.IsImageOnly(target.Model))
        {
            return "unsupported-endpoint";
        }

        string? failure = CheckCapabilities(
            target,
            tools: request.HasTools,
            parallelTools: request.HasTools,
            stream: request.StreamTrue,
            vision: request.FallbackVision,
            reasoning: request.EffortPresent && request.Effort != "none",
            thinking: request.ThinkingEnabled || request.ThinkingAdaptive);
        if (failure is not null)
        {
            return failure;
        }

        var selection = WireSelector.Select(
            ClientProtocol.AnthropicMessages,
            request.GenericFacts,
            target);
        if (selection.Rejection is not null)
        {
            return request.EffectiveFormatPresent && !target.SupportsEndpoint("/responses")
                ? "unsupported-structured-output"
                : "cross-wire-pending";
        }

        // sourceWire is the source selection's wire: CopilotMessages for a native Messages
        // request, or CopilotChat for a 0007a translated Messages request. The fallback stays
        // on that same wire.
        return selection.Decision.Wire == sourceWire ? null : "cross-wire-pending";
    }

    public static string? Rejection(OpenAiResponsesRequestFacts request, ModelProfile target) =>
        !target.SupportsEndpoint("/responses")
            ? "unsupported-endpoint"
            : CheckCapabilities(
                target,
                tools: request.HasTools,
                parallelTools: request.ParallelToolCalls,
                stream: request.StreamTrue,
                vision: request.FallbackVision,
                reasoning: request.ReasoningEffortRequested,
                thinking: false)
                ?? CheckStructuredOutput(request.StructuredOutputRequested, target);

    /// <summary>
    /// A translated Responses source (the 0010a Chat bridge) selects its target on the same wire with
    /// the same options; json_object needs no structured-output capability on the bridge.
    /// </summary>
    public static string? Rejection(
        OpenAiResponsesRequestFacts request,
        ModelProfile target,
        WireSelectionOptions options,
        UpstreamWire sourceWire)
    {
        if (sourceWire is not (UpstreamWire.CopilotChat or UpstreamWire.CopilotMessages))
        {
            return Rejection(request, target);
        }

        var selection = WireSelector.Select(ClientProtocol.OpenAiResponses, request.GenericFacts, target, options);
        if (selection.Rejection is not null || selection.Decision.Wire != sourceWire)
        {
            return "cross-wire-pending";
        }

        return CheckCapabilities(
                target,
                tools: request.HasTools,
                parallelTools: request.ParallelToolCalls,
                stream: request.StreamTrue,
                vision: request.FallbackVision,
                reasoning: request.ReasoningEffortRequested,
                thinking: false)
            ?? CheckStructuredOutput(
                request.StructuredOutputRequested
                    && !(sourceWire == UpstreamWire.CopilotChat && request.JsonObjectFormat),
                target);
    }

    private static string? CheckStructuredOutput(bool requested, ModelProfile target) =>
        requested && target.Model?.Capabilities?.Supports?.StructuredOutputs != true
            ? "unsupported-structured-output"
            : null;

    private static string? CheckCapabilities(
        ModelProfile target,
        bool tools,
        bool parallelTools,
        bool stream,
        bool vision,
        bool reasoning,
        bool thinking)
    {
        var supports = target.Model?.Capabilities?.Supports;
        if (tools && supports?.ToolCalls != true)
        {
            return "unsupported-tools";
        }

        if (parallelTools && supports?.ParallelToolCalls != true)
        {
            return "unsupported-parallel-tools";
        }

        if (stream && supports?.Streaming == false)
        {
            return "unsupported-streaming";
        }

        if (vision && supports?.Vision != true)
        {
            return "unsupported-vision";
        }

        if (reasoning && !target.IsReasoningModel)
        {
            return "unsupported-reasoning";
        }

        return thinking && !target.SupportsAdaptiveThinking && !target.IsReasoningModel
            ? "unsupported-thinking"
            : null;
    }
}
