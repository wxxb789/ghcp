using System.Net.Sockets;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.CopilotSystemOneWire;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.RequestActivity;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.Decisions;
using Ghcp.Kernel.ErrorDialect;
using Ghcp.Kernel.InboundGuard;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.RequestBody;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Features.SystemOne;

/// <summary>
/// /systemone keyed passthrough handler: strict validation, model admission requiring
/// /v1/systemone, raw-preserving model rewrite, response validation and normalized errors.
/// </summary>
public sealed class SystemOneHandler
{
    private const string SystemOneEndpointPath = "/v1/systemone";
    private const string DefaultError = "Failed to create System One response";
    private const string UnsupportedMessage = "The selected model does not support the systemone endpoint.";

    private readonly AccountRuntimeAccessor _accessor;
    private readonly SystemOneInboundAdapter _inbound;
    private readonly ModelResolver _resolver;
    private readonly RequestActivityAccessor? _activity;

    public SystemOneHandler(
        AccountRuntimeAccessor accessor,
        SystemOneInboundAdapter inbound,
        ModelResolver resolver,
        RequestActivityAccessor? activity = null)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        ArgumentNullException.ThrowIfNull(inbound);
        ArgumentNullException.ThrowIfNull(resolver);
        _accessor = accessor;
        _inbound = inbound;
        _resolver = resolver;
        _activity = activity;
    }

    public async Task HandleAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        AccountRuntime runtime = _accessor.Current;
        IRequestGuard? guard = runtime.Guard;
        RequestActivityRecorder? recorder = _activity?.Current;
        var effects = new List<string>();
        try
        {
            if (context.Request.ContentLength is { } declared && declared > RequestLimits.JsonBytes)
            {
                throw new BadHttpRequestException(RequestLimits.TooLargeMessage, StatusCodes.Status413PayloadTooLarge);
            }

            using RequestBufferLease lease = await RequestBufferLease.ReadAsync(
                context.Request.BodyReader, RequestLimits.JsonBytes, context.RequestAborted);
            ReadOnlyMemory<byte> body = lease.Memory;
            string? contentType = context.Request.ContentType;
            JsonRewriteParseResult? parsed = SystemOneRequestValidator.ParseSyntax(body, contentType);
            if (parsed is { Success: false })
            {
                throw new ProxyErrorException(ProxyError.InvalidRequest(400, "Bad Request"));
            }

            if (guard is not null)
            {
                await guard.AcquireAsync(ErrorDialectKind.OpenAi, context.RequestAborted);
            }

            DecisionInboundRequest inbound = _inbound.DecodeRequest(body, contentType);
            recorder?.RecordRequestedModel(inbound.Model);
            if (runtime.Catalog.Models is not { Count: > 0 })
            {
                await runtime.Catalog.GetModelsAsync(
                    context.RequestAborted,
                    effects,
                    recovery =>
                    {
                        if (recorder is null)
                        {
                            return;
                        }

                        recovery.AccountName = recorder.AccountName;
                        recovery.CallerRequestId = recorder.CallerRequestId;
                    });
            }

            ModelResolutionResult resolution = _resolver.Resolve(inbound.Model);
            recorder?.RecordModelMapping(new ObservedModelMapping(
                inbound.Model,
                resolution.Steps
                    .Select(static step => new ObservedModelTransform(step.TagText, step.From, step.To))
                    .ToList()));
            if (resolution.Model is null || !ModelCatalogCache.SupportsEndpoint(resolution.Model, SystemOneEndpointPath))
            {
                throw new ProxyErrorException(new ProxyError(
                    ProxyErrorKind.InvalidRequest, 400, UnsupportedMessage, Param: "model"));
            }

            string resolvedModel = resolution.ResolvedModel;
            ReadOnlyMemory<byte> upstreamBody = SystemOneRequestValidator.RewriteModel(
                inbound.RawBody, inbound.ModelValueStart, inbound.ModelValueLength, resolvedModel);
            UpstreamRecoveryRecord recovery = runtime.Dispatcher.CreateRecovery(resolvedModel, effects);
            if (recorder is not null)
            {
                recovery.AccountName = recorder.AccountName;
                recovery.CallerRequestId = recorder.CallerRequestId;
            }

            await using UpstreamExchange exchange = await runtime.Dispatcher.SendAsync(
                new UpstreamAttempt(
                    runtime.Bearer,
                    HttpMethod.Post,
                    SystemOneEndpointPath,
                    upstreamBody,
                    null,
                    UpstreamRetryClass.Capacity,
                    EffectiveModel: resolvedModel,
                    Recovery: recovery,
                    DefaultError: DefaultError),
                context.RequestAborted);
            byte[] payload = await ReadUpstreamBodyAsync(exchange, context.RequestAborted);
            exchange.Token.ThrowIfCancellationRequested();
            ReadOnlyMemory<byte> clientBody = _inbound.EncodeResponse(inbound, payload);
            exchange.Token.ThrowIfCancellationRequested();
            HttpResponse response = context.Response;
            UpstreamFailureException.CopyDiagnosticHeaders(exchange.Response, response);
            response.StatusCode = StatusCodes.Status200OK;
            response.ContentType = exchange.Response.Content.Headers.ContentType?.ToString() ?? "application/json";
            await response.Body.WriteAsync(clientBody, context.RequestAborted);
        }
        catch (Exception ex)
        {
            if (context.RequestAborted.IsCancellationRequested)
            {
                recorder?.MarkAborted();
                return;
            }

            if (context.Response.HasStarted)
            {
                context.Abort();
                return;
            }

            Exception failure = ex is TerminalCapacityException { InnerException: { } inner } ? inner : ex;
            ProxyError error = failure is UpstreamFailureException upstreamFailure
                ? DecisionErrorNormalizer.NormalizeSystemOne(
                    upstreamFailure.StatusCode,
                    upstreamFailure.RawBody,
                    DefaultError,
                    upstreamFailure.RetryAfter)
                : ProxyErrorMapping.Map(ex, false)!;
            if (failure is not UpstreamFailureException)
            {
                UpstreamFailureException.CopyDiagnosticHeaders(ex, context.Response);
            }

            recorder?.RecordError(ex is ProxyErrorException proxy && proxy.Error.Kind == ProxyErrorKind.InvalidRequest
                ? RequestErrorSanitizer.SanitizeObservedError(ex, "VALIDATION", error.HttpStatus)
                : RequestErrorSanitizer.SanitizeObservedError(ex, "HTTP", error.HttpStatus));
            await OpenAiErrorEncoder.WriteAsync(context, error);
        }
        finally
        {
            recorder?.RecordEffects(effects);
        }
    }

    private static async Task<byte[]> ReadUpstreamBodyAsync(UpstreamExchange exchange, CancellationToken clientAbort)
    {
        try
        {
            return await exchange.Response.Content.ReadAsByteArrayAsync(exchange.Token);
        }
        catch (Exception error) when ((error is IOException or HttpRequestException or ObjectDisposedException or SocketException)
            && exchange.Token.IsCancellationRequested
            && !clientAbort.IsCancellationRequested)
        {
            throw new OperationCanceledException(error.Message, error, exchange.Token);
        }
    }
}
