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
using Microsoft.AspNetCore.Http.Features;

namespace Ghcp.Features.ImagesGenerations;

/// <summary>
/// Shared image generation/edit handler: guard, content-type gate, bounded body read, JSON or
/// multipart validation, model admission, dispatch and raw JSON/SSE response handling.
/// </summary>
public sealed class ImagesHandler
{
    private readonly AccountRuntimeAccessor _accessor;
    private readonly ImagesModelAdmission _admission;
    private readonly RequestActivityAccessor? _activity;

    public ImagesHandler(
        AccountRuntimeAccessor accessor,
        ImagesModelAdmission admission,
        RequestActivityAccessor? activity = null)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        ArgumentNullException.ThrowIfNull(admission);
        _accessor = accessor;
        _admission = admission;
        _activity = activity;
    }

    public interface IImagesMultipartRequest
    {
        string? Model { get; }

        bool Stream { get; }

        void RewriteModel(string resolvedModel);

        ReadOnlyMemory<byte> Serialize();
    }

    public Task HandleGenerationsAsync(HttpContext context) =>
        HandleAsync(context, isEdit: false, parseMultipart: null);

    public Task HandleEditsAsync(
        HttpContext context,
        Func<ReadOnlyMemory<byte>, string, CancellationToken, ValueTask<IImagesMultipartRequest>> parseMultipart) =>
        HandleAsync(context, isEdit: true, parseMultipart);

    private async Task HandleAsync(
        HttpContext context,
        bool isEdit,
        Func<ReadOnlyMemory<byte>, string, CancellationToken, ValueTask<IImagesMultipartRequest>>? parseMultipart)
    {
        ArgumentNullException.ThrowIfNull(context);
        AccountRuntime runtime = _accessor.Current;
        IRequestGuard? guard = runtime.Guard;
        RequestActivityRecorder? recorder = _activity?.Current;
        var effects = new List<string>();
        RequestBufferLease? lease = null;
        try
        {
            if (guard is not null)
            {
                await guard.AcquireAsync(ErrorDialectKind.OpenAi, context.RequestAborted);
            }

            string? contentType = context.Request.ContentType;
            string mediaType = MediaTypeOf(contentType);
            bool multipart = isEdit && mediaType == "multipart/form-data";
            bool json = mediaType == "application/json";
            if (!json && !multipart)
            {
                string message = isEdit
                    ? "Content-Type must be application/json or multipart/form-data."
                    : "Content-Type must be application/json.";
                throw new ProxyErrorException(new ProxyError(
                    ProxyErrorKind.InvalidRequest, 400, message, Param: "body"));
            }

            IImagesMultipartRequest? form = null;
            ImageGenerationRequest? generation = null;
            ImageEditRequest? edit = null;
            string? requestedModel;
            bool requestStream;
            ReadOnlyMemory<byte> raw = default;
            bool hadBom = false;
            if (multipart)
            {
                AllowMultipartBodySize(context);
                lease = await ReadBodyAsync(context, RequestLimits.MultipartImageBytes);
                form = await parseMultipart!(lease.Memory, contentType!, context.RequestAborted);
                requestedModel = form.Model;
                requestStream = form.Stream;
            }
            else
            {
                lease = await ReadBodyAsync(context, RequestLimits.JsonBytes);
                raw = lease.Memory;
                JsonRewriteParseResult parsed = JsonRewriteParser.Parse(raw, rejectDuplicateKeys: true);
                if (!parsed.Success)
                {
                    throw new ProxyErrorException(new ProxyError(
                        ProxyErrorKind.InvalidRequest, 400, "The request body must be valid JSON.", Param: "body"));
                }

                hadBom = parsed.HadBom;
                if (isEdit)
                {
                    edit = ImagesRequestValidator.ValidateEdit(parsed);
                    requestedModel = edit.Model;
                    requestStream = edit.Stream;
                }
                else
                {
                    generation = ImagesRequestValidator.ValidateGeneration(parsed);
                    requestedModel = generation.Model;
                    requestStream = generation.Stream;
                }
            }

            string endpoint = isEdit ? "/v1/images/edits" : "/v1/images/generations";
            string? resolvedModel = null;
            if (requestedModel is not null)
            {
                resolvedModel = await _admission.AdmitAsync(
                    requestedModel ?? string.Empty, endpoint, context.RequestAborted, effects);
            }

            ReadOnlyMemory<byte> upstreamBody;
            var headers = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["X-Initiator"] = "user",
            };
            string? modelForUpstream = resolvedModel;
            if (multipart)
            {
                if (modelForUpstream is not null && !string.Equals(modelForUpstream, requestedModel, StringComparison.Ordinal))
                {
                    form!.RewriteModel(modelForUpstream);
                }

                upstreamBody = form!.Serialize();
                headers["content-type"] = contentType!;
            }
            else if (modelForUpstream is not null && !string.Equals(modelForUpstream, requestedModel, StringComparison.Ordinal))
            {
                upstreamBody = isEdit
                    ? ImagesRequestValidator.RewriteModel(raw, hadBom, edit!.ModelValueStart, edit.ModelValueLength, modelForUpstream)
                    : ImagesRequestValidator.RewriteModel(raw, hadBom, generation!.ModelValueStart, generation.ModelValueLength, modelForUpstream);
            }
            else
            {
                upstreamBody = hadBom ? raw[3..] : raw;
            }

            string? effectiveModel = resolvedModel ?? requestedModel;
            var recovery = runtime.Dispatcher.CreateRecovery(effectiveModel, effects);
            if (recorder is not null)
            {
                recovery.AccountName = recorder.AccountName;
                recovery.CallerRequestId = recorder.CallerRequestId;
            }

            await using UpstreamExchange exchange = await runtime.Dispatcher.SendAsync(
                new UpstreamAttempt(
                    runtime.Bearer,
                    HttpMethod.Post,
                    endpoint,
                    upstreamBody,
                    headers,
                    UpstreamRetryClass.Capacity,
                    EffectiveModel: effectiveModel,
                    Recovery: recovery,
                    DefaultError: isEdit ? "Failed to edit images" : "Failed to generate images"),
                context.RequestAborted);
            string upstreamMediaType = exchange.Response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            bool stream = requestStream
                || string.Equals(upstreamMediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase);
            HttpResponse response = context.Response;
            if (stream)
            {
                recorder?.MarkStreaming();
                recorder?.MarkStreamOwned();
                UpstreamFailureException.CopyDiagnosticHeaders(exchange.Response, response);
                await ImagesStreamWriter.WriteStreamAsync(exchange, response, context.RequestAborted, recorder);
                return;
            }

            byte[] payload = await ReadUpstreamBodyAsync(exchange, context.RequestAborted);
            exchange.Token.ThrowIfCancellationRequested();
            if (!JsonRewriteParser.Parse(payload, rejectDuplicateKeys: false).Success)
            {
                throw new ProxyErrorException(ProxyError.Internal("upstream response body is not valid JSON"));
            }

            exchange.Token.ThrowIfCancellationRequested();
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
            lease?.Dispose();
            recorder?.RecordEffects(effects);
        }
    }

    private static string MediaTypeOf(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return string.Empty;
        }

        int semicolon = contentType.IndexOf(';');
        string mediaType = (semicolon >= 0 ? contentType[..semicolon] : contentType).Trim();
        return mediaType.ToLowerInvariant();
    }

    private static void AllowMultipartBodySize(HttpContext context)
    {
        IHttpMaxRequestBodySizeFeature? feature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false })
        {
            feature.MaxRequestBodySize = RequestLimits.MultipartImageBytes;
        }
    }

    private static async ValueTask<RequestBufferLease> ReadBodyAsync(HttpContext context, int maxBytes)
    {
        if (context.Request.ContentLength is { } declared && declared > maxBytes)
        {
            throw new BadHttpRequestException(RequestLimits.TooLargeMessage, StatusCodes.Status413PayloadTooLarge);
        }

        return await RequestBufferLease.ReadAsync(
            context.Request.BodyReader, maxBytes, context.RequestAborted);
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
