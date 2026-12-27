using Ghcp.Features.CopilotMessagesWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;
using SelectedWire = Ghcp.Features.WireSelection.WireSelection;

namespace Ghcp.Features.GenerativePipeline;

public sealed partial class GenerativePipelineRunner
{
    private GenerationPlan PrepareTranslatedChatResponses(
        OpenAiChatRequestFacts facts,
        ModelResolutionResult resolution,
        ModelProfile profile,
        CopilotRequestContext clientContext,
        RequestBufferLease lease,
        SelectedWire selection)
    {
        OpenAiChatDecoded decoded;
        CopilotResponsesEncodedRequest encoded;
        CopilotResponsesPatchPlan plan;
        try
        {
            decoded = ChatClient.Decode(
                lease,
                facts,
                profile,
                resolution.ResolvedModel,
                clientContext,
                UpstreamWire.CopilotResponses);
            encoded = ResponsesWire.Encode(decoded.Request, profile, _requestPolicies);
            plan = ResponsesWire.BuildTranslated(encoded.Facts, profile, clientContext, _requestPolicies);
        }
        catch (ConversationTranslationException exception)
        {
            throw new ProxyErrorException(
                ChatClient.MapTranslationFailure(exception, UpstreamWire.CopilotResponses));
        }

        return new(
            plan.RequestOps,
            plan.Headers,
            [.. decoded.Effects, .. encoded.Effects, .. plan.Effects],
            selection,
            "Failed to create responses",
            GenerationOutput.TranslatedChatResponses,
            encoded.Body,
            null,
            new OpenAiChatResponseContext(decoded.Request.Streaming.IncludeUsage),
            resolution.Steps,
            plan.PatchFacts);
    }

    private static GenerationPlan PrepareTranslatedChatMessages(
        OpenAiChatRequestFacts facts,
        ModelResolutionResult resolution,
        ModelProfile profile,
        CopilotRequestContext clientContext,
        RequestBufferLease lease,
        SelectedWire selection)
    {
        OpenAiChatDecoded decoded;
        CopilotMessagesEncodedRequest encoded;
        try
        {
            decoded = ChatClient.Decode(
                lease,
                facts,
                profile,
                resolution.ResolvedModel,
                clientContext,
                UpstreamWire.CopilotMessages);
            encoded = MessagesWire.Encode(decoded.Request, profile);
        }
        catch (ConversationTranslationException exception)
        {
            throw new ProxyErrorException(
                ChatClient.MapTranslationFailure(exception, UpstreamWire.CopilotMessages));
        }

        return new(
            [],
            encoded.Headers,
            [.. decoded.Effects, .. encoded.Effects],
            selection,
            "Failed to create messages",
            GenerationOutput.TranslatedChatMessages,
            encoded.Body,
            null,
            new OpenAiChatResponseContext(decoded.Request.Streaming.IncludeUsage), resolution.Steps);
    }
}
