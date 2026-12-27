using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.Wire;
using SelectedWire = Ghcp.Features.WireSelection.WireSelection;

namespace Ghcp.Features.GenerativePipeline;

public sealed partial class GenerativePipelineRunner
{
    private ModelResolutionResult? FindFallbackTarget(
        ModelResolver modelResolver,
        string sourceModel,
        GenerationRequest request,
        SelectedWire selection)
    {
        if (sourceModel.Length == 0
            || !_overloadFallbacks.TryGetTarget(sourceModel, out string? targetId)
            || targetId == sourceModel)
        {
            return null;
        }

        ModelResolutionResult resolution = modelResolver.Resolve(targetId, request.ResolutionScope);
        if (resolution.Reason != ModelResolutionReason.Exact || resolution.Model is null)
        {
            return null;
        }

        if (RejectsImageOnlyModel(request.Protocol, resolution))
        {
            return null;
        }

        var profile = new ModelProfile(resolution.Model, resolution.Reason);
        UpstreamWire sourceWire = selection.Decision.Wire;
        var selectionOptions = new WireSelectionOptions(
            _responsesChatCompletionsFallback,
            DisableCrossWireReach: !_crossWireReach);
        string? rejection = request.ProtocolFacts switch
        {
            OpenAiChatRequestFacts chat =>
                selection.Decision.Tier == PassthroughTier.Translated
                    ? OverloadFallbackEligibility.Rejection(chat, profile, selectionOptions, sourceWire)
                    : OverloadFallbackEligibility.Rejection(chat, profile),
            AnthropicMessagesRequestFacts messages =>
                OverloadFallbackEligibility.Rejection(messages, profile, sourceWire),
            OpenAiResponsesRequestFacts responses =>
                selection.Decision.Tier == PassthroughTier.Translated
                    && sourceWire is UpstreamWire.CopilotChat or UpstreamWire.CopilotMessages
                    ? OverloadFallbackEligibility.Rejection(
                        responses,
                        profile,
                        selectionOptions,
                        sourceWire)
                    : OverloadFallbackEligibility.Rejection(responses, profile),
            _ => throw UnsupportedProtocol(),
        };

        return rejection is null ? resolution : null;
    }

    private async Task<(UpstreamExchange Exchange, GenerationPlan Plan)?> TryDispatchFallbackAsync(
        PipelineActiveRuntime active,
        SelectedWire sourceSelection,
        GenerationRequest request,
        ModelResolutionResult target,
        HttpContext context,
        CopilotRequestContext clientContext,
        RequestBufferLease lease,
        JsonRewriteBuffer output,
        UpstreamRecoveryRecord recovery,
        UpstreamTimeoutPolicy timeout,
        CancellationToken cancellationToken)
    {
        try
        {
            // The original bytes and facts survive the source attempts. Only the target-dependent
            // plan changes; in particular the target's clamping starts from the client's max_tokens.
            var targetResolution = new ModelResolutionResult(request.Model, target.ResolvedModel, target.Model);
            bool reachOff = request.ProtocolFacts is OpenAiChatRequestFacts
                && sourceSelection.Decision.Tier == PassthroughTier.PassthroughPatched;
            GenerationPlan plan = Prepare(
                request,
                targetResolution,
                context,
                clientContext,
                lease,
                enableCrossWireReach: !reachOff);
            RecordFallbackAttemptEffects(_activityAccessor?.Current, plan.Effects);
            ReadOnlyMemory<byte> body = Encode(request, plan, lease, output);
            recovery.RetryLimit = recovery.RetryCount;
            UpstreamExchange exchange = await DispatchAsync(
                active,
                request,
                plan,
                target.ResolvedModel,
                body,
                recovery,
                timeout,
                cancellationToken,
                fallbackAttempt: true);
            return (exchange, plan);
        }
        catch (Exception error) when (error is FallbackCooldownException || !recovery.FallbackFetchStarted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (recovery.FallbackFetchStarted)
            {
                timeout.Token.ThrowIfCancellationRequested();
            }

            // An ineligible, cooled, or otherwise undispatched fallback does not replace the source error.
            return null;
        }
    }
}
