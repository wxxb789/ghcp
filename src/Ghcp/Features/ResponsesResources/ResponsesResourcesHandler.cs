using System.Buffers;
using System.Net.Sockets;
using Ghcp.Features.AccountRouting;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.RequestActivity;
using Ghcp.Features.ResponsesEmulator;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamRecovery;
using Ghcp.Kernel.ErrorDialect;
using Ghcp.Kernel.InboundGuard;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.RequestTargetPath;
using Ghcp.Kernel.UpstreamCredentials;
using Ghcp.Kernel.Wire;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Primitives;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.Features.ResponsesResources;

/// <summary>Resource routes for Responses: input_tokens, retrieve, input_items and delete.</summary>
public sealed class ResponsesResourcesHandler
{
    private const int InitialBufferSize = 16 * 1024;

    private static readonly CopilotResponsesAdapter ResponsesWire = new();

    private readonly AccountRuntimeAccessor _accessor;
    private readonly bool _useFunctionApplyPatch;
    private readonly RequestActivityAccessor? _activity;

    public ResponsesResourcesHandler(
        AccountRuntimeAccessor accessor,
        ResponsesShapingOptions? shapingOptions = null,
        RequestActivityAccessor? activity = null)
    {
        ArgumentNullException.ThrowIfNull(accessor);
        _accessor = accessor;
        _useFunctionApplyPatch = shapingOptions?.UseFunctionApplyPatch ?? true;
        _activity = activity;
    }

    public Task HandleInputTokensAsync(HttpContext context) =>
        RunAsync(context, Capture(), async active =>
        {
            byte[] body = await ReadBodyAsync(context);
            string? contentType = context.Request.ContentType;
            JsonRewriteParseResult? parsed = OpenAiResponsesRequestValidator.ParseSyntax(body, contentType);
            if (parsed is { Success: false })
            {
                throw new ProxyErrorException(ProxyError.InvalidRequest(400, "Bad Request"));
            }

            await AcquireGuardAsync(active, context);
            OpenAiResponsesValidationResult validation = OpenAiResponsesRequestValidator.ValidateSchema(
                body,
                contentType,
                parsed,
                _useFunctionApplyPatch,
                inputTokensMode: true);
            if (validation.Error is { } error)
            {
                throw new ProxyErrorException(error);
            }

            OpenAiResponsesRequestFacts facts = validation.Facts!;
            if (active.Emulator is not null)
            {
                byte[] local = ResponsesEmulatorResources.InputTokens(active.Emulator, facts, active.Catalog);
                await WriteLocalJsonAsync(context, local);
                return;
            }

            CopilotResponsesPatchPlan plan = ResponsesWire.BuildInputTokens(facts);
            ReadOnlyMemory<byte> bodyWithoutBom = facts.HadBom ? body.AsMemory(3) : body;
            using var output = new JsonRewriteBuffer(Math.Max(256, bodyWithoutBom.Length + 64));
            JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(
                bodyWithoutBom,
                plan.RequestOps,
                facts.GenericFacts,
                headers: null,
                output);
            CopilotRequestContext clientContext = CopilotRequestContext.Read(context.Request.Headers);
            CopilotRequestContext normalizedContext = SubagentMarker.Apply(clientContext, facts.Marker);
            Dictionary<string, string> headers = InitiatorResolution.BuildResponsesContextHeaders(normalizedContext);
            await DispatchAsync(active, context, HttpMethod.Post, "responses/input_tokens", headers,
                rewritten.Body, UpstreamRetryClass.EffectFree, "Failed to create response input tokens");
        });

    public Task HandleRetrieveAsync(HttpContext context) =>
        RunAsync(context, Capture(), async active =>
        {
            await AcquireGuardAsync(active, context);
            string id = ResolveResponseId(context, inputItems: false);
            ResponsesResourceQuery query = ResponsesResourceQuery.ParseRetrieve(context.Request.QueryString.Value);
            if (query.Error is { } error)
            {
                throw new ProxyErrorException(error);
            }

            if (active.Emulator is not null)
            {
                byte[] local = ResponsesEmulatorResources.Retrieve(active.Emulator, id);
                await WriteLocalJsonAsync(context, local);
                return;
            }

            string relativePath = "responses/" + ResponsesResourceQuery.EncodeComponent(id);
            string queryString = query.ToRetrieveQueryString();
            if (queryString.Length > 0)
            {
                relativePath += "?" + queryString;
            }

            await DispatchAsync(active, context, HttpMethod.Get, relativePath, BuildResourceHeaders(context),
                null, UpstreamRetryClass.EffectFree, "Failed to get response");
        });

    public Task HandleInputItemsAsync(HttpContext context) =>
        RunAsync(context, Capture(), async active =>
        {
            await AcquireGuardAsync(active, context);
            string id = ResolveResponseId(context, inputItems: true);
            ResponsesResourceQuery query = ResponsesResourceQuery.ParseInputItems(context.Request.QueryString.Value);
            if (query.Error is { } error)
            {
                throw new ProxyErrorException(error);
            }

            if (active.Emulator is not null)
            {
                byte[] local = ResponsesEmulatorResources.ListInputItems(
                    active.Emulator,
                    id,
                    query.After,
                    query.Limit is { } limit ? (int)limit : null,
                    query.Order);
                await WriteLocalJsonAsync(context, local);
                return;
            }

            string relativePath = "responses/" + ResponsesResourceQuery.EncodeComponent(id) + "/input_items";
            string queryString = query.ToInputItemsQueryString();
            if (queryString.Length > 0)
            {
                relativePath += "?" + queryString;
            }

            await DispatchAsync(active, context, HttpMethod.Get, relativePath, BuildResourceHeaders(context),
                null, UpstreamRetryClass.EffectFree, "Failed to get response input items");
        });

    public Task HandleDeleteAsync(HttpContext context) =>
        RunAsync(context, Capture(), async active =>
        {
            await AcquireGuardAsync(active, context);
            string id = ResolveResponseId(context, inputItems: false);
            if (active.Emulator is not null)
            {
                byte[] local = ResponsesEmulatorResources.Delete(active.Emulator, id);
                await WriteLocalJsonAsync(context, local);
                return;
            }

            string relativePath = "responses/" + ResponsesResourceQuery.EncodeComponent(id);
            await DispatchAsync(active, context, HttpMethod.Delete, relativePath, BuildResourceHeaders(context),
                null, UpstreamRetryClass.None, "Failed to delete response");
        });

    private ActiveRuntime Capture()
    {
        AccountRuntime runtime = _accessor.Current;
        return new ActiveRuntime(
            runtime.Dispatcher,
            runtime.Bearer,
            runtime.Guard,
            _activity?.Current,
            runtime.ResponsesEmulator,
            runtime.Catalog);
    }

    private static async Task WriteLocalJsonAsync(HttpContext context, byte[] payload)
    {
        context.Response.StatusCode = 200;
        context.Response.ContentType = "application/json";
        await context.Response.Body.WriteAsync(payload, context.RequestAborted);
    }

    private static ValueTask AcquireGuardAsync(ActiveRuntime active, HttpContext context) =>
        active.Guard?.AcquireAsync(ErrorDialectKind.OpenAi, context.RequestAborted) ?? ValueTask.CompletedTask;

    private static async Task DispatchAsync(
        ActiveRuntime active,
        HttpContext context,
        HttpMethod method,
        string relativePath,
        IReadOnlyDictionary<string, string> headers,
        ReadOnlyMemory<byte>? body,
        UpstreamRetryClass retryClass,
        string defaultError)
    {
        var effects = new List<string>();
        UpstreamRecoveryRecord recovery = active.Dispatcher.CreateRecovery(null, effects);
        if (active.Recorder is not null)
        {
            recovery.AccountName = active.Recorder.AccountName;
            recovery.CallerRequestId = active.Recorder.CallerRequestId;
        }

        try
        {
            await using UpstreamExchange exchange = await active.Dispatcher.SendAsync(
                new UpstreamAttempt(
                    active.Bearer,
                    method,
                    relativePath,
                    body,
                    headers,
                    retryClass,
                    Recovery: recovery,
                    DefaultError: defaultError),
                context.RequestAborted);
            HttpResponse response = context.Response;
            byte[] payload;
            try
            {
                payload = await exchange.Response.Content.ReadAsByteArrayAsync(exchange.Token);
            }
            catch (Exception error) when (error is IOException or HttpRequestException or ObjectDisposedException or SocketException
                && exchange.Token.IsCancellationRequested
                && !context.RequestAborted.IsCancellationRequested)
            {
                throw new OperationCanceledException(error.Message, error, exchange.Token);
            }

            JsonRewriteParseResult parsed = JsonRewriteParser.Parse(payload, rejectDuplicateKeys: false);
            if (!parsed.Success)
            {
                // The deadline may have expired while the body was projected: a local 500 must not
                // replace the timeout.
                exchange.Token.ThrowIfCancellationRequested();
                throw new ProxyErrorException(ProxyError.Internal("upstream response body is not valid JSON"));
            }

            // The deadline may have expired while the body was projected; a 200 must not follow it.
            exchange.Token.ThrowIfCancellationRequested();
            CopyDiagnosticHeaders(exchange.Response, response);
            response.StatusCode = 200;
            response.ContentType = "application/json";
            await response.Body.WriteAsync(payload, context.RequestAborted);
        }
        finally
        {
            active.Recorder?.RecordEffects(effects);
        }
    }

    private static Dictionary<string, string> BuildResourceHeaders(HttpContext context)
    {
        CopilotRequestContext clientContext = CopilotRequestContext.Read(context.Request.Headers);
        Dictionary<string, string> headers = InitiatorResolution.BuildResponsesContextHeaders(clientContext);
        headers["content-type"] = "application/json";
        return headers;
    }

    private static string ResolveResponseId(HttpContext context, bool inputItems)
    {
        string? rawTarget = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
        string rawPath = string.IsNullOrEmpty(rawTarget)
            ? string.Empty
            : RequestTargetPath.Extract(rawTarget, string.Empty);
        string? id = null;
        if (rawPath.Length > 0)
        {
            id = ResolveIdFromPath(rawPath, inputItems);
        }
        else if (context.Request.RouteValues.TryGetValue("responseId", out object? routeValue))
        {
            // Hosts without RawTarget (for example TestServer) resolve RouteValues from the
            // already-decoded path; use the value verbatim, never percent-decoding it twice.
            id = routeValue?.ToString();
        }

        if (string.IsNullOrEmpty(id))
        {
            throw new ProxyErrorException(new ProxyError(
                ProxyErrorKind.InvalidRequest,
                400,
                "Response id is required.",
                Param: "response_id"));
        }

        return id;
    }

    private static string? ResolveIdFromPath(string rawPath, bool inputItems)
    {
        if (rawPath.Length == 0)
        {
            return null;
        }

        if (rawPath.Length > 1 && rawPath.EndsWith('/'))
        {
            rawPath = rawPath[..^1];
        }

        string? prefix = rawPath.StartsWith("/v1/responses/", StringComparison.Ordinal)
            ? "/v1/responses/"
            : rawPath.StartsWith("/responses/", StringComparison.Ordinal)
                ? "/responses/"
                : null;
        if (prefix is null)
        {
            return null;
        }

        string rest = rawPath[prefix.Length..];
        if (inputItems)
        {
            if (!rest.EndsWith("/input_items", StringComparison.Ordinal))
            {
                return null;
            }

            rest = rest[..^"/input_items".Length];
        }

        return rest.Length > 0 && rest.IndexOf('/') < 0
            ? ResponsesResourceQuery.DecodePathSegment(rest)
            : null;
    }

    private static async Task RunAsync(HttpContext context, ActiveRuntime active, Func<ActiveRuntime, Task> action)
    {
        try
        {
            await action(active);
        }
        catch (Exception ex)
        {
            RequestActivityRecorder? recorder = active.Recorder;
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
            ProxyError mapped = ProxyErrorMapping.Map(ex)!;
            recorder?.RecordError(ex is ProxyErrorException proxy && proxy.Error.Kind == ProxyErrorKind.InvalidRequest
                ? RequestErrorSanitizer.SanitizeObservedError(ex, "VALIDATION", mapped.HttpStatus)
                : RequestErrorSanitizer.SanitizeObservedError(ex, "HTTP", mapped.HttpStatus));
            await OpenAiErrorEncoder.WriteAsync(context, mapped);
        }
    }

    private static async Task<byte[]> ReadBodyAsync(HttpContext context)
    {
        byte[]? buffer = null;
        int length = 0;
        try
        {
            buffer = ArrayPool<byte>.Shared.Rent(InitialBufferSize);
            System.IO.Pipelines.PipeReader reader = context.Request.BodyReader;
            while (true)
            {
                System.IO.Pipelines.ReadResult result = await reader.ReadAsync(context.RequestAborted);
                System.Buffers.ReadOnlySequence<byte> sequence = result.Buffer;
                int required = length + (int)sequence.Length;
                if (required > buffer.Length)
                {
                    byte[] larger = ArrayPool<byte>.Shared.Rent(required);
                    buffer.AsSpan(0, length).CopyTo(larger);
                    ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
                    buffer = larger;
                }

                foreach (ReadOnlyMemory<byte> segment in sequence)
                {
                    segment.Span.CopyTo(buffer.AsSpan(length));
                    length += segment.Length;
                }

                reader.AdvanceTo(sequence.End);
                if (result.IsCompleted)
                {
                    break;
                }
            }

            return buffer.AsSpan(0, length).ToArray();
        }
        finally
        {
            if (buffer is not null)
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }
    }

    private static void CopyDiagnosticHeaders(HttpResponseMessage upstreamResponse, HttpResponse response)
    {
        foreach (var header in upstreamResponse.Headers.NonValidated)
        {
            if (IsDiagnosticHeader(header.Key))
            {
                response.Headers[header.Key] = header.Value.Count == 1
                    ? new StringValues(header.Value.ToString())
                    : new StringValues(header.Value.ToArray());
            }
        }

        foreach (var header in upstreamResponse.Content.Headers.NonValidated)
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

    private sealed record ActiveRuntime(
        UpstreamDispatcher Dispatcher,
        IUpstreamBearerSource Bearer,
        IRequestGuard? Guard,
        RequestActivityRecorder? Recorder,
        ResponsesEmulatorState? Emulator,
        ModelCatalogCache Catalog);
}
