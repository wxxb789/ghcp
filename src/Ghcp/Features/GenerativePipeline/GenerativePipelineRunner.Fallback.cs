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

namespace Ghcp.Features.GenerativePipeline;

public sealed partial class GenerativePipelineRunner
{
    internal static IReadOnlyList<ModelTraceStep> ComposeFallbackTrace(
        string sourceModel,
        string targetModel,
        IReadOnlyList<ModelTraceStep> sourceTrace)
    {
        return [.. sourceTrace, new ModelTraceStep(ModelTraceTag.OverloadFallback, sourceModel, targetModel)];
    }

    private ModelResolutionResult? FindFallbackTarget(
        ModelResolver modelResolver,
        string sourceModel,
        GenerationRequest request)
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
        var selectionOptions = new WireSelectionOptions(
            _responsesChatCompletionsFallback,
            DisableCrossWireReach: !_crossWireReach,
            ResponsesEmulator: _responsesOfficialEmulator);
        string? rejection = request.ProtocolFacts switch
        {
            OpenAiChatRequestFacts chat => OverloadFallbackEligibility.Rejection(chat, profile),
            AnthropicMessagesRequestFacts messages =>
                OverloadFallbackEligibility.Rejection(messages, profile, selectionOptions),
            OpenAiResponsesRequestFacts responses =>
                OverloadFallbackEligibility.Rejection(responses, profile, selectionOptions),
            _ => throw UnsupportedProtocol(),
        };

        return rejection is null ? resolution : null;
    }

    private async Task<(UpstreamExchange Exchange, GenerationPlan Plan)?> TryDispatchFallbackAsync(
        PipelineActiveRuntime active,
        IReadOnlyList<ModelTraceStep> sourceTrace,
        string sourceModel,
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
            GenerationPlan plan = Prepare(
                request,
                targetResolution,
                context,
                clientContext,
                lease);
            RecordFallbackAttemptEffects(_activityAccessor?.Current, plan.Effects);
            ReadOnlyMemory<byte> body = Encode(request, plan, lease, output);
            plan = AttachEmulatorEffectiveInput(request, plan, body);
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
            GenerationPlan traced = plan with
            {
                ModelTrace = ComposeFallbackTrace(sourceModel, target.ResolvedModel, sourceTrace),
            };
            return (exchange, traced);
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
