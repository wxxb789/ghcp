using System.IO.Pipelines;
using System.Net.Sockets;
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
using Ghcp.Features.RequestActivity;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ErrorDialect;
using Ghcp.Kernel.InboundGuard;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.UpstreamCredentials;
using Ghcp.Kernel.Wire;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using SelectedWire = Ghcp.Features.WireSelection.WireSelection;

namespace Ghcp.Features.GenerativePipeline;

public sealed partial class GenerativePipelineRunner
{
    private static readonly OpenAiChatAdapter ChatClient = new();
    private static readonly OpenAiResponsesAdapter ResponsesClient = new();
    private static readonly AnthropicMessagesAdapter MessagesClient = new();
    private static readonly CopilotChatAdapter ChatWire = new();
    private static readonly CopilotMessagesAdapter MessagesWire = new();
    private static readonly CopilotResponsesAdapter ResponsesWire = new();

    private readonly ModelResolver _modelResolver;
    private readonly ModelRoutingOptions _modelRouting;
    private readonly AccountRuntimeAccessor _accessor;
    private readonly ILogger<GenerativePipelineRunner>? _logger;
    private readonly OverloadFallbackMap _overloadFallbacks;
    private readonly bool _useFunctionApplyPatch;
    private readonly bool _responsesChatCompletionsFallback;
    private readonly RequestActivityAccessor? _activityAccessor;
    private readonly bool _crossWireReach;

    public GenerativePipelineRunner(
        AccountRuntimeAccessor accessor,
        ModelResolver modelResolver,
        ILogger<GenerativePipelineRunner>? logger = null,
        ResponsesShapingOptions? shapingOptions = null,
        OverloadFallbackMap? overloadFallbacks = null,
        ModelRoutingOptions? modelRouting = null,
        RequestActivityAccessor? activityAccessor = null)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        ArgumentNullException.ThrowIfNull(modelResolver);
        _accessor = accessor;
        _modelResolver = modelResolver;
        _modelRouting = modelRouting ?? ModelRoutingOptions.Empty;
        _logger = logger;
        _overloadFallbacks = overloadFallbacks ?? OverloadFallbackMap.Empty;
        _useFunctionApplyPatch = shapingOptions?.UseFunctionApplyPatch ?? true;
        _responsesChatCompletionsFallback = shapingOptions?.ResponsesChatCompletionsFallback ?? false;
        _activityAccessor = activityAccessor;
        _crossWireReach = shapingOptions?.CrossWireReach ?? true;
    }

    public Task<PatchOutcome?> ExecuteAsync(
        HttpContext context,
        ClientProtocol clientProtocol,
        CancellationToken cancellationToken) =>
        ExecuteAsync(context, clientProtocol, RequestBufferLease.ReadAsync, cancellationToken);

    internal async Task<PatchOutcome?> ExecuteAsync(
        HttpContext context,
        ClientProtocol clientProtocol,
        Func<PipeReader, CancellationToken, ValueTask<RequestBufferLease>> readLease,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RequestActivityRecorder? recorder = _activityAccessor?.Current;

        RequestBufferLease? lease = null;
        try
        {
            lease = await readLease(context.Request.BodyReader, cancellationToken);
            PatchOutcome outcome = await ExecuteWithLeaseAsync(context, clientProtocol, lease, cancellationToken);
            if (!cancellationToken.IsCancellationRequested)
            {
                await context.Response.StartAsync(cancellationToken);
            }

            return outcome;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            recorder?.MarkAborted();
            throw;
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested
            && ex is IOException or HttpRequestException or SocketException or ObjectDisposedException)
        {
            recorder?.MarkAborted();
            throw new OperationCanceledException(ex.Message, ex, cancellationToken);
        }
        catch (Exception ex)
        {
            ProxyError? error = ProxyErrorMapping.Map(ex, cancellationToken.IsCancellationRequested);
            RecordDispatchFailure(recorder, ex, error, cancellationToken);

            if (error is not null)
            {
                if (!context.Response.HasStarted)
                {
                    UpstreamFailureException.CopyDiagnosticHeaders(ex, context.Response);
                    if (clientProtocol == ClientProtocol.AnthropicMessages)
                    {
                        await AnthropicErrorEncoder.WriteAsync(context, error);
                    }
                    else
                    {
                        await OpenAiErrorEncoder.WriteAsync(context, error);
                    }
                }
                else
                {
                    context.Abort();
                }
            }

            return null;
        }
        finally
        {
            lease?.Dispose();
        }
    }

    private async Task<PatchOutcome> ExecuteWithLeaseAsync(
        HttpContext context,
        ClientProtocol clientProtocol,
        RequestBufferLease lease,
        CancellationToken cancellationToken)
    {
        PipelineActiveRuntime active = Capture();
        ReadOnlyMemory<byte> requestBody = lease.Memory;
        string? contentType = context.Request.ContentType;
        JsonRewriteParseResult? parsed = null;
        if (active.Guard is not null)
        {
            parsed = ParseSyntax(clientProtocol, requestBody, contentType);
            if (parsed is { Success: false })
            {
                throw new ProxyErrorException(ProxyError.InvalidRequest(400, "Bad Request"));
            }

            ErrorDialectKind dialect = clientProtocol == ClientProtocol.AnthropicMessages
                ? ErrorDialectKind.Anthropic
                : ErrorDialectKind.OpenAi;
            await active.Guard.AcquireAsync(dialect, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        using UpstreamTimeoutPolicy timeout = active.Dispatcher.CreateTimeout(cancellationToken);
        string? anthropicBeta = context.Request.Headers.TryGetValue("anthropic-beta", out StringValues betaHeader) ? betaHeader.ToString() : null;
        GenerationRequest request = ValidateRequest(
            clientProtocol,
            requestBody,
            contentType,
            parsed,
            active.Guard,
            active.ModelResolver,
            active.Account,
            anthropicBeta,
            out ModelResolutionResult? resolvedSource);
        ModelResolutionResult source = resolvedSource ?? active.ModelResolver.Resolve(request.Model, request.ResolutionScope);
        CopilotRequestContext clientContext = CopilotRequestContext.Read(context.Request.Headers);
        GenerationPlan plan = Prepare(request, source, context, clientContext, lease);
        RequestActivityRecorder? recorder = _activityAccessor?.Current;
        if (request.Stream)
        {
            recorder?.MarkStreaming();
            recorder?.MarkStreamOwned();
        }

        RecordSourceActivity(recorder, request, source, plan.Selection, plan.Effects);
        bool offerLocalModelCooldown = FindFallbackTarget(
            active.ModelResolver,
            source.ResolvedModel,
            request,
            plan.Selection) is not null;
        var effects = new List<string>();
        UpstreamRecoveryRecord recovery = active.Dispatcher.CreateRecovery(source.ResolvedModel, effects);
        if (recorder is not null)
        {
            recovery.AccountName = recorder.AccountName;
            recovery.CallerRequestId = recorder.CallerRequestId;
        }

        using var output = new JsonRewriteBuffer(Math.Max(256, request.Body.Length + 64));
        ReadOnlyMemory<byte> body = Encode(request, plan, lease, output);
        UpstreamExchange exchange;
        OverloadFallback? fallback = null;
        HttpResponse response = context.Response;
        try
        {
            try
            {
                exchange = await DispatchAsync(
                    active,
                    request,
                    plan,
                    source.ResolvedModel,
                    body,
                    recovery,
                    timeout,
                    cancellationToken,
                    offerLocalModelCooldown: offerLocalModelCooldown);
            }
            catch (TerminalCapacityException error) when (error.IsTerminalCapacity529)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (error.Recovery.SourceModel is not { } sourceId
                    || FindFallbackTarget(active.ModelResolver, sourceId, request, plan.Selection) is not { } target
                    || !error.TryClaimFallback())
                {
                    throw;
                }

                recorder?.BeginEffectBuffer();
                var served = await TryDispatchFallbackAsync(
                    active,
                    plan.Selection,
                    request,
                    target,
                    context,
                    clientContext,
                    lease,
                    output,
                    error.Recovery,
                    timeout,
                    cancellationToken);
                if (served is not { } hop)
                {
                    recorder?.DiscardEffectBuffer();
                    throw;
                }

                recorder?.CommitEffectBuffer();
                (exchange, plan) = hop;
                fallback = new OverloadFallback(sourceId, target.ResolvedModel);
                RecordFallbackActivity(recorder, request, source, target.ResolvedModel, hop.Plan.Selection);
            }
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            UpstreamFailureException.CopyDiagnosticHeaders(error, response);
            throw;
        }

        PatchTerminal terminal;
        using (exchange)
        {
            int recoveryEffectCount = effects.Count;
            recorder?.RecordEffects(effects);
            effects.InsertRange(0, plan.Effects);
            int planEffectCount = plan.Effects.Count;
            OverloadFallbackModelDisclosure? disclosure = fallback is null ? null : new(fallback.Target);
            if (request.Stream)
            {
                CopyDiagnosticHeaders(exchange.Response, response);
                terminal = await WriteGenerationStreamAsync(
                    clientProtocol,
                    plan.Output,
                    plan.BridgeContext,
                    plan.ChatContext,
                    exchange,
                    response,
                    effects,
                    disclosure,
                    cancellationToken);
            }
            else
            {
                terminal = await WriteGenerationJsonAsync(
                    clientProtocol,
                    plan.Output,
                    plan.BridgeContext,
                    plan.ChatContext,
                    exchange,
                    response,
                    effects,
                    disclosure,
                    cancellationToken);
            }

            recorder?.RecordEffects(effects.Skip(planEffectCount + recoveryEffectCount));
            recorder?.RecordTerminal(terminal);
        }

        return new PatchOutcome(plan.Headers, effects, plan.Selection)
        {
            Terminal = terminal,
            OverloadFallback = fallback,
            ModelTrace = plan.ModelTrace,
        };
    }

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
                    ? AnthropicMessagesRequestValidator.Validate(body, contentType, acceptToolReference: false)
                    : AnthropicMessagesRequestValidator.ValidateSchema(body, contentType, parsed, acceptToolReference: false);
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
                    clientContext);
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

    private static GenerationPlan PrepareTranslatedResponses(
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
            encoded = ResponsesWire.Encode(decoded, profile);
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

        CopilotResponsesPatchPlan plan = ResponsesWire.BuildTranslated(planFacts, profile, clientContext);
        return new(
            plan.RequestOps,
            plan.Headers,
            [.. encoded.Effects, .. plan.Effects],
            selection,
            "Failed to create responses",
            GenerationOutput.TranslatedMessagesResponses,
            encoded.Body,
            null,
            null, resolution.Steps);
    }

    private static ReadOnlyMemory<byte> Encode(
        GenerationRequest request,
        GenerationPlan plan,
        RequestBufferLease lease,
        JsonRewriteBuffer output)
    {
        // A translated cell supplies its own body; the shared upstream ops still run over it.
        ReadOnlyMemory<byte> source = plan.PreEncodedBody ?? request.Body;
        if (plan.PreEncodedBody is not null && plan.Ops.Count == 0)
        {
            // The 0007a Chat cell carries no ops: parsing and re-emitting the encoded body would add a
            // full pass over bytes that are already final.
            return source;
        }

        JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(
            source,
            plan.Ops,
            request.Facts,
            headers: null,
            output);
        return rewritten.BodyChanged
            ? rewritten.Body
            : plan.PreEncodedBody ?? lease.TransportMemory(request.HadBom ? 3 : 0);
    }

    private static bool RejectsImageOnlyModel(ClientProtocol protocol, ModelResolutionResult resolution) =>
        protocol != ClientProtocol.OpenAiResponses && ModelResolver.IsImageOnly(resolution.Model);

    private static Task<UpstreamExchange> DispatchAsync(
        PipelineActiveRuntime active,
        GenerationRequest request,
        GenerationPlan plan,
        string model,
        ReadOnlyMemory<byte> body,
        UpstreamRecoveryRecord recovery,
        UpstreamTimeoutPolicy timeout,
        CancellationToken cancellationToken,
        bool offerLocalModelCooldown = false,
        bool fallbackAttempt = false) =>
        active.Dispatcher.SendAsync(
            new UpstreamAttempt(
                active.Bearer,
                HttpMethod.Post,
                PathFor(plan.Selection.Decision.Wire),
                body,
                plan.Headers,
                UpstreamRetryClass.Capacity,
                EffectiveModel: model,
                Recovery: recovery,
                Timeout: timeout,
                FallbackAttempt: fallbackAttempt,
                OfferLocalModelCooldown: offerLocalModelCooldown,
                DefaultError: plan.DefaultError),
            cancellationToken);

    private void LogPlanWarnings(CopilotMessagesPatchPlan plan)
    {
        if (_logger is null)
        {
            return;
        }

        if (plan.SamplingTemperature is { } temperature && plan.SamplingTopP is { } topP)
        {
            LogSamplingFiltered(_logger, topP, temperature);
        }

        if (plan.ClampedMaxTokensRequested is { } requested && plan.ClampedMaxTokensLimit is { } limit)
        {
            LogMaxTokensClamped(_logger, requested, limit);
        }
    }

    private static ProxyErrorException UnsupportedProtocol() =>
        new(ProxyError.InvalidRequest(400, "Unsupported client protocol"));

    private static ReadOnlyMemory<byte> WithoutBom(ReadOnlyMemory<byte> body, bool hadBom) => hadBom ? body[3..] : body;

    private static string PathFor(UpstreamWire wire) => wire switch
    {
        UpstreamWire.CopilotChat => ChatWire.Path,
        UpstreamWire.CopilotMessages => MessagesWire.Path,
        UpstreamWire.CopilotResponses => "responses",
        _ => throw new NotSupportedException($"upstream wire {wire} is not implemented"),
    };

    // ghcp retains upstream diagnostics on both successful and failed exchanges (delta diagnostic-headers).
    private static void CopyDiagnosticHeaders(HttpResponseMessage upstream, HttpResponse response)
    {
        foreach (var header in upstream.Headers.NonValidated)
        {
            if (IsDiagnosticHeader(header.Key))
            {
                response.Headers[header.Key] = header.Value.Count == 1
                    ? new StringValues(header.Value.ToString())
                    : new StringValues(header.Value.ToArray());
            }
        }

        foreach (var header in upstream.Content.Headers.NonValidated)
        {
            if (IsDiagnosticHeader(header.Key))
            {
                response.Headers[header.Key] = header.Value.Count == 1
                    ? new StringValues(header.Value.ToString())
                    : new StringValues(header.Value.ToArray());
            }
        }
    }

    private static bool IsDiagnosticHeader(string name) =>
        name.Equals("retry-after", StringComparison.OrdinalIgnoreCase)
        || name.Equals("x-github-request-id", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("x-ratelimit-", StringComparison.OrdinalIgnoreCase);

    private enum GenerationOutput : byte
    {
        Passthrough,
        TranslatedMessages,
        TranslatedMessagesResponses,
        TranslatedResponsesBridge,
        TranslatedChatResponses,
        TranslatedChatMessages,
        TranslatedResponsesMessages,
    }

    private readonly record struct GenerationRequest(
        object ProtocolFacts,
        string Model,
        RequestFacts Facts,
        ReadOnlyMemory<byte> Body,
        bool Stream,
        ModelResolutionScope ResolutionScope,
        ClientProtocol Protocol,
        bool HadBom);

    private readonly record struct GenerationPlan(
        IReadOnlyList<JsonRewriteOp> Ops,
        IReadOnlyDictionary<string, string> Headers,
        IReadOnlyList<string> Effects,
        SelectedWire Selection,
        string DefaultError,
        GenerationOutput Output,
        ReadOnlyMemory<byte>? PreEncodedBody,
        OpenAiResponsesBridgeContext? BridgeContext,
        OpenAiChatResponseContext? ChatContext,
        IReadOnlyList<ModelTraceStep> ModelTrace);

    private PipelineActiveRuntime Capture()
    {
        AccountRuntime runtime = _accessor.Current;
        return new PipelineActiveRuntime(runtime, runtime.Dispatcher, runtime.Bearer, _modelResolver, runtime.Guard);
    }

    private sealed record PipelineActiveRuntime(
        AccountRuntime Account,
        UpstreamDispatcher Dispatcher,
        IUpstreamBearerSource Bearer,
        ModelResolver ModelResolver,
        IRequestGuard? Guard);
}
