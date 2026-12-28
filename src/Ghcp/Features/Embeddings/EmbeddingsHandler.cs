using System.Net.Sockets;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.RequestActivity;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ErrorDialect;
using Ghcp.Kernel.InboundGuard;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.RequestBody;
using Microsoft.AspNetCore.Http;

namespace Ghcp.Features.Embeddings;

public sealed class EmbeddingsHandler
{
    private readonly AccountRuntimeAccessor _accessor;
    private readonly RequestActivityAccessor? _activity;

    public EmbeddingsHandler(AccountRuntimeAccessor accessor, RequestActivityAccessor? activity = null)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        _accessor = accessor;
        _activity = activity;
    }

    /// <summary>Preserves caller fields, lexemes and key order; wraps only a string input in a one-element array.</summary>
    internal static ReadOnlyMemory<byte> NormalizeRequest(EmbeddingsRequest request, ReadOnlyMemory<byte> body)
    {
        ReadOnlyMemory<byte> slice = request.HadBom ? body[3..] : body;
        if (!request.InputIsString)
        {
            return slice;
        }

        int start = request.InputValueStart;
        int length = request.InputValueLength;
        byte[] result = new byte[slice.Length + 2];
        slice.Span[..start].CopyTo(result);
        result[start] = (byte)'[';
        slice.Span.Slice(start, length).CopyTo(result.AsSpan(start + 1));
        result[start + 1 + length] = (byte)']';
        slice.Span[(start + length)..].CopyTo(result.AsSpan(start + length + 2));
        return result;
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
            JsonRewriteParseResult? parsed = EmbeddingsRequestValidator.ParseSyntax(body, contentType);
            if (parsed is { Success: false })
            {
                throw new ProxyErrorException(ProxyError.InvalidRequest(400, "Bad Request"));
            }

            if (guard is not null)
            {
                await guard.AcquireAsync(ErrorDialectKind.OpenAi, context.RequestAborted);
            }

            EmbeddingsRequest request = EmbeddingsRequestValidator.Validate(body, contentType, parsed);
            recorder?.RecordRequestedModel(request.Model);
            ReadOnlyMemory<byte> normalized = NormalizeRequest(request, body);
            var recovery = runtime.Dispatcher.CreateRecovery(request.Model, effects);
            if (recorder is not null)
            {
                recovery.AccountName = recorder.AccountName;
                recovery.CallerRequestId = recorder.CallerRequestId;
            }

            await using UpstreamExchange exchange = await runtime.Dispatcher.SendAsync(
                new UpstreamAttempt(
                    runtime.Bearer,
                    HttpMethod.Post,
                    "embeddings",
                    normalized,
                    null,
                    UpstreamRetryClass.EffectFree,
                    EffectiveModel: request.Model,
                    Recovery: recovery,
                    DefaultError: "Failed to create embeddings"),
                context.RequestAborted);
            byte[] payload = await ReadUpstreamBodyAsync(exchange, context.RequestAborted);
            exchange.Token.ThrowIfCancellationRequested();
            if (!JsonRewriteParser.Parse(payload, rejectDuplicateKeys: false).Success)
            {
                throw new ProxyErrorException(ProxyError.Internal("upstream response body is not valid JSON"));
            }

            exchange.Token.ThrowIfCancellationRequested();
            HttpResponse response = context.Response;
            UpstreamFailureException.CopyDiagnosticHeaders(exchange.Response, response);
            response.StatusCode = StatusCodes.Status200OK;
            response.ContentType = exchange.Response.Content.Headers.ContentType?.ToString() ?? "application/json";
            await response.Body.WriteAsync(payload, context.RequestAborted);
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

            UpstreamFailureException.CopyDiagnosticHeaders(ex, context.Response);
            ProxyError error = ProxyErrorMapping.Map(ex, false)!;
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
