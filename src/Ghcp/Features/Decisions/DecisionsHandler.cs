using System.Net.Sockets;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.CopilotDecisionsWire;
using Ghcp.Features.CopilotSystemOneWire;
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

namespace Ghcp.Features.Decisions;

/// <summary>
/// /decisions handler: bounded/guarded strict validation, model admission, native or translated
/// System One dispatch, raw-preserving client responses and normalized errors.
/// </summary>
public sealed class DecisionsHandler
{
    private const string NativeDefaultError = "Failed to create decisions response";
    private const string SystemOneDefaultError = "Failed to create System One response";

    private readonly AccountRuntimeAccessor _accessor;
    private readonly DecisionModelAdmission _admission;
    private readonly DecisionsInboundAdapter _inbound;
    private readonly CopilotDecisionsAdapter _nativeWire;
    private readonly CopilotSystemOneAdapter _systemOneWire;
    private readonly RequestActivityAccessor? _activity;

    public DecisionsHandler(
        AccountRuntimeAccessor accessor,
        DecisionModelAdmission admission,
        DecisionsInboundAdapter inbound,
        CopilotDecisionsAdapter nativeWire,
        CopilotSystemOneAdapter systemOneWire,
        RequestActivityAccessor? activity = null)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        ArgumentNullException.ThrowIfNull(admission);
        ArgumentNullException.ThrowIfNull(inbound);
        ArgumentNullException.ThrowIfNull(nativeWire);
        ArgumentNullException.ThrowIfNull(systemOneWire);
        _accessor = accessor;
        _admission = admission;
        _inbound = inbound;
        _nativeWire = nativeWire;
        _systemOneWire = systemOneWire;
        _activity = activity;
    }

    public async Task HandleAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        AccountRuntime runtime = _accessor.Current;
        IRequestGuard? guard = runtime.Guard;
        RequestActivityRecorder? recorder = _activity?.Current;
        var effects = new List<string>();
        IDecisionOutboundWire? wire = null;
        DecisionRequest? request = null;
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
            JsonRewriteParseResult? parsed = DecisionsRequestValidator.ParseSyntax(body, contentType);
            if (parsed is { Success: false })
            {
                throw new ProxyErrorException(ProxyError.InvalidRequest(400, "Bad Request"));
            }

            if (guard is not null)
            {
                await guard.AcquireAsync(ErrorDialectKind.OpenAi, context.RequestAborted);
            }

            DecisionInboundRequest inbound = _inbound.DecodeRequest(body, contentType);
            request = inbound.Request!;
            DecisionModelAdmission.AdmissionResult admitted = await _admission.AdmitAsync(
                request, context.RequestAborted, effects);
            wire = admitted.Native ? _nativeWire : _systemOneWire;
            ReadOnlyMemory<byte> upstreamBody = wire.BuildRequest(request, admitted.ResolvedModelId, inbound.RawBody);
            UpstreamRecoveryRecord recovery = runtime.Dispatcher.CreateRecovery(admitted.ResolvedModelId, effects);
            if (recorder is not null)
            {
                recovery.AccountName = recorder.AccountName;
                recovery.CallerRequestId = recorder.CallerRequestId;
            }

            await using UpstreamExchange exchange = await runtime.Dispatcher.SendAsync(
                new UpstreamAttempt(
                    runtime.Bearer,
                    HttpMethod.Post,
                    wire.WireName,
                    upstreamBody,
                    null,
                    UpstreamRetryClass.Capacity,
                    EffectiveModel: admitted.ResolvedModelId,
                    Recovery: recovery,
                    DefaultError: admitted.Native ? NativeDefaultError : SystemOneDefaultError),
                context.RequestAborted);
            byte[] payload = await ReadUpstreamBodyAsync(exchange, context.RequestAborted);
            exchange.Token.ThrowIfCancellationRequested();
            DecisionResponse? decisionResponse = wire.DecodeResponse(request, payload, out ReadOnlyMemory<byte> rawResponse);
            byte[] clientBody = decisionResponse is null
                ? _inbound.EncodeResponse(inbound, rawResponse).ToArray()
                : _inbound.EncodeResponse(inbound, DecisionsResponseWriter.Write(decisionResponse)).ToArray();
            exchange.Token.ThrowIfCancellationRequested();
            HttpResponse response = context.Response;
            UpstreamFailureException.CopyDiagnosticHeaders(exchange.Response, response);
            response.StatusCode = StatusCodes.Status200OK;
            response.ContentType = "application/json";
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
            ProxyError error;
            if (failure is UpstreamFailureException upstreamFailure && wire is not null && request is not null)
            {
                bool native = wire.WireName == CopilotDecisionsAdapter.WirePath;
                if (native)
                {
                    UpstreamFailureException.CopyDiagnosticHeaders(ex, context.Response);
                }

                error = wire.NormalizeError(
                    upstreamFailure.StatusCode,
                    native ? upstreamFailure.Body : upstreamFailure.RawBody,
                    upstreamFailure.Message,
                    upstreamFailure.RetryAfter,
                    request);
            }
            else
            {
                UpstreamFailureException.CopyDiagnosticHeaders(ex, context.Response);
                error = ProxyErrorMapping.Map(ex, false)!;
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
