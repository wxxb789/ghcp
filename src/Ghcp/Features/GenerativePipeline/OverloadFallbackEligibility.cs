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

    public static string? Rejection(
        AnthropicMessagesRequestFacts request,
        ModelProfile target,
        WireSelectionOptions options)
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
            target,
            options);
        if (selection.Rejection is not null)
        {
            return "unsupported-structured-output";
        }

        return null;
    }

    public static string? Rejection(
        OpenAiResponsesRequestFacts request,
        ModelProfile target,
        WireSelectionOptions options)
    {
        var selection = WireSelector.Select(ClientProtocol.OpenAiResponses, request.GenericFacts, target, options);
        if (selection.Rejection is not null)
        {
            return "unsupported-endpoint";
        }

        string? failure = CheckCapabilities(
            target,
            tools: request.HasTools,
            parallelTools: request.ParallelToolCalls,
            stream: request.StreamTrue,
            vision: request.FallbackVision,
            reasoning: request.ReasoningEffortRequested,
            thinking: false);
        if (failure is not null)
        {
            return failure;
        }

        bool jsonMode = selection.Decision.Wire == UpstreamWire.CopilotChat && request.JsonObjectFormat;
        return CheckStructuredOutput(request.StructuredOutputRequested && !jsonMode, target);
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
