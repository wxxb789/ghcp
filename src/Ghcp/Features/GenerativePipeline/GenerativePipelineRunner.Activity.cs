using Ghcp.Features.ModelResolution;
using Ghcp.Features.RequestActivity;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;
using SelectedWire = Ghcp.Features.WireSelection.WireSelection;

namespace Ghcp.Features.GenerativePipeline;

public sealed partial class GenerativePipelineRunner
{
    internal static ObservedRequestPath MapObservedPath(PassthroughTier tier) => tier switch
    {
        PassthroughTier.ForwardRaw => ObservedRequestPath.ForwardRaw,
        PassthroughTier.PassthroughPatched => ObservedRequestPath.PassthroughPatched,
        _ => ObservedRequestPath.Translated,
    };

    private static void RecordSourceActivity(
        RequestActivityRecorder? recorder,
        GenerationRequest request,
        ModelResolutionResult source,
        SelectedWire selection,
        IReadOnlyList<string> planEffects)
    {
        if (recorder is null)
        {
            return;
        }

        recorder.RecordRequestedModel(source.RequestedModel);
        recorder.RecordModelMapping(new ObservedModelMapping(source.RequestedModel, BuildSourceSteps(source)));
        RecordStrategyAndPath(recorder, request.Protocol, selection);
        recorder.RecordEffects(planEffects);
    }

    private static void RecordFallbackActivity(
        RequestActivityRecorder? recorder,
        GenerationRequest request,
        ModelResolutionResult source,
        string targetModel,
        SelectedWire selection)
    {
        if (recorder is null)
        {
            return;
        }

        var steps = BuildSourceSteps(source);
        steps.Add(new ObservedModelTransform("OVERLOAD_FALLBACK", source.ResolvedModel, targetModel));
        recorder.RecordModelMapping(new ObservedModelMapping(source.RequestedModel, steps));
        RecordStrategyAndPath(recorder, request.Protocol, selection);
    }

    private static void RecordFallbackAttemptEffects(RequestActivityRecorder? recorder, IReadOnlyList<string> planEffects)
    {
        recorder?.RecordEffects(planEffects);
    }

    private static List<ObservedModelTransform> BuildSourceSteps(ModelResolutionResult source)
    {
        var steps = new List<ObservedModelTransform>(1);
        if (source.Changed)
        {
            string tag = source.Reason == ModelResolutionReason.Family ? "MODEL_RESOLVE" : "AUTO_CORRECT";
            steps.Add(new ObservedModelTransform(tag, source.RequestedModel, source.ResolvedModel));
        }

        return steps;
    }

    private static void RecordStrategyAndPath(
        RequestActivityRecorder recorder,
        ClientProtocol protocol,
        SelectedWire selection)
    {
        string protocolName = ProtocolName(protocol);
        string strategy = StrategyName(protocol, selection);
        recorder.RecordStrategy(strategy);
        string? strategyEffect = RequestEffectCatalog.EffectForStrategy(protocolName, strategy);
        if (strategyEffect is not null)
        {
            recorder.RecordEffect(strategyEffect);
        }

        recorder.RecordPath(MapObservedPath(selection.Decision.Tier));
    }

    private static string ProtocolName(ClientProtocol protocol) => protocol switch
    {
        ClientProtocol.OpenAiChat => "openai-chat",
        ClientProtocol.AnthropicMessages => "anthropic-messages",
        ClientProtocol.OpenAiResponses => "responses",
        _ => "unknown",
    };

    private static string StrategyName(ClientProtocol protocol, SelectedWire selection)
    {
        if (protocol == ClientProtocol.OpenAiChat)
        {
            return "chat-completions";
        }

        if (protocol == ClientProtocol.AnthropicMessages)
        {
            if (selection.Decision.Tier == PassthroughTier.PassthroughPatched)
            {
                return "native-messages";
            }

            return selection.Decision.Wire == UpstreamWire.CopilotResponses
                ? "responses-api"
                : "chat-completions";
        }

        return selection.Decision.Tier == PassthroughTier.PassthroughPatched
            ? "responses-passthrough"
            : "responses-chat-completions";
    }

    private static void RecordDispatchFailure(
        RequestActivityRecorder? recorder,
        Exception error,
        ProxyError? mapped,
        CancellationToken cancellationToken)
    {
        if (recorder is null)
        {
            return;
        }

        if (cancellationToken.IsCancellationRequested && mapped is null)
        {
            recorder.MarkAborted();
        }
        else
        {
            recorder.RecordError(ActivityErrorSummary(error, mapped));
        }
    }

    private static string ActivityErrorSummary(Exception error, ProxyError? mapped)
    {
        if (error is ProxyErrorException proxy)
        {
            return proxy.Error.Kind == ProxyErrorKind.InvalidRequest
                ? RequestErrorSanitizer.SanitizeObservedError(error, "VALIDATION", proxy.Error.HttpStatus)
                : RequestErrorSanitizer.SanitizeObservedError(error, "HTTP", proxy.Error.HttpStatus);
        }

        if (error is UpstreamFailureException failure)
        {
            return RequestErrorSanitizer.SanitizeObservedError(error, "HTTP", failure.StatusCode);
        }

        return mapped is null
            ? "Unhandled proxy error"
            : RequestErrorSanitizer.SanitizeObservedError(error, "HTTP", mapped.HttpStatus);
    }
}
