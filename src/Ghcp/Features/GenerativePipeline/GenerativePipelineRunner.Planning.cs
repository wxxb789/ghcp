using Ghcp.Features.AccountRouting;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotMessagesWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.ModelRoutingPolicy;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.InboundGuard;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Wire;
using Microsoft.Extensions.Primitives;
using SelectedWire = Ghcp.Features.WireSelection.WireSelection;

namespace Ghcp.Features.GenerativePipeline;

public sealed partial class GenerativePipelineRunner
{
    private static JsonRewriteParseResult? ParseSyntax(
        ClientProtocol protocol,
        ReadOnlyMemory<byte> body,
        string? contentType) => protocol switch
        {
            ClientProtocol.OpenAiChat => OpenAiChatRequestValidator.ParseSyntax(body, contentType),
            ClientProtocol.AnthropicMessages => AnthropicMessagesRequestValidator.ParseSyntax(body, contentType),
            ClientProtocol.OpenAiResponses => OpenAiResponsesRequestValidator.ParseSyntax(body, contentType),
            _ => throw UnsupportedProtocol(),
        };

    private GenerationRequest ValidateRequest(
        ClientProtocol protocol,
        ReadOnlyMemory<byte> body,
        string? contentType,
        JsonRewriteParseResult? parsed,
        IRequestGuard? guard,
        ModelResolver modelResolver,
        AccountRuntime account,
        string? anthropicBeta,
        out ModelResolutionResult? resolvedSource)
    {
        resolvedSource = null;
        switch (protocol)
        {
            case ClientProtocol.OpenAiChat:
                OpenAiChatValidationResult strict = guard is null
                    ? OpenAiChatRequestValidator.Validate(body, contentType)
                    : OpenAiChatRequestValidator.ValidateSchema(body, contentType, parsed);
                OpenAiChatValidationResult translated = guard is null
                    ? OpenAiChatRequestValidator.ValidateTranslated(body, contentType)
                    : OpenAiChatRequestValidator.ValidateSchemaTranslated(body, contentType, parsed);
                string? model = strict.Facts?.Model
                    ?? translated.Facts?.Model
                    ?? OpenAiChatRequestValidator.TryReadModel(body, parsed);
                OpenAiChatValidationResult selected = strict;
                if (model is not null)
                {
                    ModelResolutionResult resolved = ModelRoutingResolver.Resolve(
                        modelResolver,
                        account.Catalog,
                        _modelRouting,
                        model,
                        ModelResolutionScope.Chat,
                        messagesFacts: null);
                    var profile = new ModelProfile(resolved.Model, resolved.Reason);
                    SelectedWire wireSelection = WireSelector.Select(
                        ClientProtocol.OpenAiChat,
                        new RequestFacts(),
                        profile,
                        new WireSelectionOptions(
                            _responsesChatCompletionsFallback,
                            DisableCrossWireReach: !_crossWireReach));
                    selected = wireSelection.Decision.Tier == PassthroughTier.Translated ? translated : strict;
                    resolvedSource = resolved;
                }

                if (selected.Error is { } chatError)
                {
                    throw new ProxyErrorException(chatError);
                }

                OpenAiChatRequestFacts chatFacts = selected.Facts!;
                return new GenerationRequest(
                    chatFacts,
                    chatFacts.Model,
                    chatFacts.GenericFacts,
                    WithoutBom(body, chatFacts.HadBom),
                    chatFacts.StreamTrue,
                    ModelResolutionScope.Chat,
                    protocol,
                    chatFacts.HadBom);
            case ClientProtocol.AnthropicMessages:
                AnthropicMessagesValidationResult messages = guard is null
                    ? AnthropicMessagesRequestValidator.Validate(body, contentType, acceptToolReference: _requestPolicies.AcceptToolReference)
                    : AnthropicMessagesRequestValidator.ValidateSchema(body, contentType, parsed, acceptToolReference: _requestPolicies.AcceptToolReference);
                if (messages.Error is { } messagesError)
                {
                    throw new ProxyErrorException(messagesError);
                }

                AnthropicMessagesRequestFacts messagesFacts = messages.Facts!;
                var routingFacts = new MessagesRoutingFacts(
                    messagesFacts.CompactSystemPromptStart, messagesFacts.HasTools, messagesFacts.ThinkingPresent,
                    messagesFacts.FallbackVision,
                    ContextBetaParser.ExtendsContext(anthropicBeta));
                resolvedSource = ModelRoutingResolver.Resolve(
                    modelResolver,
                    account.Catalog,
                    _modelRouting,
                    messagesFacts.Model,
                    ModelResolutionScope.Messages,
                    routingFacts);
                return new(
                    messagesFacts,
                    messagesFacts.Model,
                    messagesFacts.GenericFacts,
                    WithoutBom(body, messagesFacts.HadBom),
                    messagesFacts.StreamTrue,
                    ModelResolutionScope.Messages,
                    protocol,
                    messagesFacts.HadBom);
            case ClientProtocol.OpenAiResponses:
                OpenAiResponsesValidationResult responses = guard is null
                    ? ResponsesClient.Validate(body, contentType, _useFunctionApplyPatch)
                    : ResponsesClient.ValidateSchema(body, contentType, parsed, _useFunctionApplyPatch);
                if (responses.Error is { } responsesError)
                {
                    throw new ProxyErrorException(responsesError);
                }

                OpenAiResponsesRequestFacts responsesFacts = responses.Facts!;
                resolvedSource = ModelRoutingResolver.Resolve(
                    modelResolver,
                    account.Catalog,
                    _modelRouting,
                    responsesFacts.Model,
                    ModelResolutionScope.Responses,
                    messagesFacts: null);
                return new(
                    responsesFacts,
                    responsesFacts.Model,
                    responsesFacts.GenericFacts,
                    WithoutBom(body, responsesFacts.HadBom),
                    responsesFacts.StreamTrue,
                    ModelResolutionScope.Responses,
                    protocol,
                    responsesFacts.HadBom);
            default:
                throw UnsupportedProtocol();
        }
    }

    private GenerationPlan Prepare(
        GenerationRequest request,
        ModelResolutionResult resolution,
        HttpContext context,
        CopilotRequestContext clientContext,
        RequestBufferLease lease,
        bool enableCrossWireReach = true)
    {
        var profile = new ModelProfile(resolution.Model, resolution.Reason);
        SelectedWire selection = WireSelector.Select(
            request.Protocol,
            request.Facts,
            profile,
            new WireSelectionOptions(
                _responsesChatCompletionsFallback,
                DisableCrossWireReach: !_crossWireReach || !enableCrossWireReach));
        switch (request.ProtocolFacts)
        {
            case OpenAiChatRequestFacts chatFacts:
                if (selection.Rejection is { } chatRejection)
                {
                    throw new ProxyErrorException(chatRejection);
                }

                if (selection.Decision.Tier == PassthroughTier.Translated)
                {
                    return selection.Decision.Wire == UpstreamWire.CopilotResponses
                        ? PrepareTranslatedChatResponses(
                            chatFacts, resolution, profile, clientContext, lease, selection)
                        : PrepareTranslatedChatMessages(
                            chatFacts, resolution, profile, clientContext, lease, selection);
                }

                CopilotChatPatchPlan chat = ChatWire.BuildPassthrough(chatFacts, resolution, clientContext);
                return new(
                    chat.RequestOps,
                    chat.Headers,
                    chat.Effects,
                    selection,
                    "Failed to create chat completions",
                    GenerationOutput.Passthrough,
                    null,
                    null,
                    null, resolution.Steps);
            case AnthropicMessagesRequestFacts messagesFacts:
                if (selection.Rejection is { } messagesRejection)
                {
                    throw new ProxyErrorException(messagesRejection);
                }

                if (selection.Decision.Tier == PassthroughTier.Translated)
                {
                    return selection.Decision.Wire == UpstreamWire.CopilotResponses
                        ? PrepareTranslatedResponses(
                            messagesFacts, resolution, profile, clientContext, lease, selection)
                        : PrepareTranslatedChat(
                            messagesFacts, resolution, clientContext, lease, selection);
                }

                string? beta = context.Request.Headers.TryGetValue("anthropic-beta", out StringValues betaValues)
                    ? betaValues.ToString()
                    : null;
                CopilotMessagesPatchPlan messages = MessagesWire.BuildPassthrough(
                    messagesFacts,
                    resolution,
                    profile,
                    clientContext,
                    beta);
                LogPlanWarnings(messages);
                return new(
                    messages.RequestOps,
                    messages.Headers,
                    messages.Effects,
                    selection,
                    "Failed to create messages",
                    GenerationOutput.Passthrough,
                    null,
                    null,
                    null, resolution.Steps);
            case OpenAiResponsesRequestFacts responsesFacts:
                if (selection.Rejection is null
                    && selection.Decision.Tier == PassthroughTier.Translated
                    && selection.Decision.Wire == UpstreamWire.CopilotChat)
                {
                    ResponsesChatBridgeEncoded bridge = ResponsesChatBridgeRequest.Encode(
                        ResponsesClient,
                        lease,
                        responsesFacts,
                        profile,
                        resolution,
                        clientContext,
                        _useFunctionApplyPatch);
                    return new(
                        [],
                        bridge.Encoded.Headers,
                        bridge.Effects,
                        selection,
                        "Failed to create chat completions",
                        GenerationOutput.TranslatedResponsesBridge,
                        bridge.Encoded.Body,
                        bridge.Context,
                        null, resolution.Steps);
                }

                if (selection.Rejection is null
                    && selection.Decision.Tier == PassthroughTier.Translated
                    && selection.Decision.Wire == UpstreamWire.CopilotMessages)
                {
                    ResponsesMessagesEncoded bridge = ResponsesMessagesRequest.Encode(
                        ResponsesClient,
                        lease,
                        responsesFacts,
                        profile,
                        resolution,
                        clientContext,
                        _useFunctionApplyPatch);
                    return new(
                        [],
                        bridge.Encoded.Headers,
                        bridge.Effects,
                        selection,
                        "Failed to create messages",
                        GenerationOutput.TranslatedResponsesMessages,
                        bridge.Encoded.Body,
                        bridge.Context,
                        null, resolution.Steps);
                }

                CopilotResponsesPatchPlan responses = ResponsesWire.BuildPassthrough(
                    responsesFacts,
                    resolution,
                    profile,
                    clientContext,
                    _requestPolicies);
                if (selection.Rejection is { } responsesRejection)
                {
                    throw new ProxyErrorException(responsesRejection);
                }

                return new(
                    responses.RequestOps,
                    responses.Headers,
                    responses.Effects,
                    selection,
                    "Failed to create responses",
                    GenerationOutput.Passthrough,
                    null,
                    null,
                    null, resolution.Steps);
            default:
                throw UnsupportedProtocol();
        }
    }

    private static GenerationPlan PrepareTranslatedChat(
        AnthropicMessagesRequestFacts facts,
        ModelResolutionResult resolution,
        CopilotRequestContext clientContext,
        RequestBufferLease lease,
        SelectedWire selection)
    {
        ConversationRequest decoded;
        CopilotChatEncodedRequest encoded;
        try
        {
            decoded = MessagesClient.Decode(lease, facts, resolution.ResolvedModel, clientContext);
            encoded = ChatWire.Encode(decoded);
        }
        catch (ConversationTranslationException exception)
        {
            throw new ProxyErrorException(
                MessagesClient.MapTranslationFailure(exception, UpstreamWire.CopilotChat));
        }

        return new(
            [],
            encoded.Headers,
            encoded.Effects,
            selection,
            "Failed to create chat completions",
            GenerationOutput.TranslatedMessages,
            encoded.Body,
            null,
            null, resolution.Steps);
    }

    private GenerationPlan PrepareTranslatedResponses(
        AnthropicMessagesRequestFacts facts,
        ModelResolutionResult resolution,
        ModelProfile profile,
        CopilotRequestContext clientContext,
        RequestBufferLease lease,
        SelectedWire selection)
    {
        ConversationRequest decoded;
        CopilotResponsesEncodedRequest encoded;
        try
        {
            decoded = MessagesClient.Decode(lease, facts, resolution.ResolvedModel, clientContext);
            encoded = ResponsesWire.Encode(decoded, profile, _requestPolicies);
        }
        catch (ConversationTranslationException exception)
        {
            throw new ProxyErrorException(
                MessagesClient.MapTranslationFailure(exception, UpstreamWire.CopilotResponses));
        }

        var planFacts = encoded.Facts;
        if (facts.Marker is { } marker)
        {
            planFacts = planFacts with { Marker = marker };
        }

        CopilotResponsesPatchPlan plan = ResponsesWire.BuildTranslated(
            planFacts,
            profile,
            clientContext,
            _requestPolicies);
        return new(
            plan.RequestOps,
            plan.Headers,
            [.. encoded.Effects, .. plan.Effects],
            selection,
            "Failed to create responses",
            GenerationOutput.TranslatedMessagesResponses,
            encoded.Body,
            null,
            null,
            resolution.Steps,
            plan.PatchFacts);
    }
}
