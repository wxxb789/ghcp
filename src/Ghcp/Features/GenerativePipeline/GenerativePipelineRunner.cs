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
    private readonly RequestPolicyOptions _requestPolicies;
    private readonly AccountRuntimeAccessor _accessor;
    private readonly ILogger<GenerativePipelineRunner>? _logger;
    private readonly OverloadFallbackMap _overloadFallbacks;
    private readonly bool _useFunctionApplyPatch;
    private readonly bool _responsesChatCompletionsFallback;
    private readonly RequestActivityAccessor? _activityAccessor;
    private readonly bool _crossWireReach;
    private readonly bool _responsesOfficialEmulator;

    public GenerativePipelineRunner(
        AccountRuntimeAccessor accessor,
        ModelResolver modelResolver,
        ILogger<GenerativePipelineRunner>? logger = null,
        ResponsesShapingOptions? shapingOptions = null,
        OverloadFallbackMap? overloadFallbacks = null,
        ModelRoutingOptions? modelRouting = null,
        RequestPolicyOptions? requestPolicies = null,
        RequestActivityAccessor? activityAccessor = null)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        ArgumentNullException.ThrowIfNull(modelResolver);
        _accessor = accessor;
        _modelResolver = modelResolver;
        _modelRouting = modelRouting ?? ModelRoutingOptions.Empty;
        _requestPolicies = requestPolicies ?? RequestPolicyOptions.Default;
        _logger = logger;
        _overloadFallbacks = overloadFallbacks ?? OverloadFallbackMap.Empty;
        _useFunctionApplyPatch = shapingOptions?.UseFunctionApplyPatch ?? true;
        _responsesChatCompletionsFallback = shapingOptions?.ResponsesChatCompletionsFallback ?? false;
        _activityAccessor = activityAccessor;
        _crossWireReach = shapingOptions?.CrossWireReach ?? true;
        _responsesOfficialEmulator = shapingOptions?.ResponsesOfficialEmulator ?? false;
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
            active.Account.ResponsesEmulator,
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
            request) is not null;
        var effects = new List<string>();
        UpstreamRecoveryRecord recovery = active.Dispatcher.CreateRecovery(source.ResolvedModel, effects);
        if (recorder is not null)
        {
            recovery.AccountName = recorder.AccountName;
            recovery.CallerRequestId = recorder.CallerRequestId;
        }

        using var output = new JsonRewriteBuffer(Math.Max(256, request.Body.Length + 64));
        ReadOnlyMemory<byte> body = Encode(request, plan, lease, output);
        plan = AttachEmulatorEffectiveInput(request, plan, body);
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
                    || FindFallbackTarget(active.ModelResolver, sourceId, request) is not { } target
                    || !error.TryClaimFallback())
                {
                    throw;
                }

                recorder?.BeginEffectBuffer();
                var served = await TryDispatchFallbackAsync(
                    active,
                    plan.ModelTrace,
                    source.ResolvedModel,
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
                RecordFallbackActivity(recorder, request, source, plan.ModelTrace, plan.Selection);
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
                    cancellationToken,
                    plan.Emulator);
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
                    cancellationToken,
                    plan.Emulator);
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
            plan.RewriteFacts ?? request.Facts,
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
        TranslatedResponsesEmulator,
    }

    private readonly record struct GenerationRequest(
        object ProtocolFacts,
        string Model,
        RequestFacts Facts,
        ReadOnlyMemory<byte> Body,
        bool Stream,
        ModelResolutionScope ResolutionScope,
        ClientProtocol Protocol,
        bool HadBom,
        ResponsesEmulatorAttempt? Emulator = null);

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
        IReadOnlyList<ModelTraceStep> ModelTrace,
        RequestFacts? RewriteFacts = null,
        ResponsesEmulatorPlanContext? Emulator = null);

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
