using System.Buffers;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.RequestTargetPath;
using Ghcp.Kernel.UpstreamCredentials;
using Ghcp.Kernel.Wire;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Primitives;

namespace Ghcp.Features.ResponsesResources;

/// <summary>Resource routes for Responses: input_tokens, retrieve, input_items and delete.</summary>
public sealed class ResponsesResourcesHandler
{
    private const int InitialBufferSize = 16 * 1024;

    private readonly UpstreamDispatcher _dispatcher;
    private readonly IUpstreamBearerSource _bearerSource;
    private readonly bool _useFunctionApplyPatch;

    public ResponsesResourcesHandler(
        UpstreamDispatcher dispatcher,
        IUpstreamBearerSource bearerSource,
        ResponsesShapingOptions? shapingOptions = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(bearerSource);
        _dispatcher = dispatcher;
        _bearerSource = bearerSource;
        _useFunctionApplyPatch = shapingOptions?.UseFunctionApplyPatch ?? true;
    }

    public Task HandleInputTokensAsync(HttpContext context) =>
        RunAsync(context, async () =>
        {
            byte[] body = await ReadBodyAsync(context);
            OpenAiResponsesValidationResult validation = OpenAiResponsesRequestValidator.Validate(
                body,
                context.Request.ContentType,
                _useFunctionApplyPatch,
                inputTokensMode: true);
            if (validation.Error is { } error)
            {
                throw new ProxyErrorException(error);
            }

            OpenAiResponsesRequestFacts facts = validation.Facts!;
            CopilotResponsesPatchPlan plan = CopilotResponsesPatchPlan.BuildInputTokens(facts);
            ReadOnlyMemory<byte> bodyWithoutBom = facts.HadBom ? body.AsMemory(3) : body;
            using var output = new JsonRewriteBuffer(Math.Max(256, bodyWithoutBom.Length + 64));
            JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(
                bodyWithoutBom,
                plan.RequestOps,
                facts.GenericFacts,
                headers: null,
                output);
            byte[] requestBody = rewritten.BodyChanged
                ? rewritten.Body.ToArray()
                : bodyWithoutBom.ToArray();

            CopilotRequestContext clientContext = CopilotRequestContext.Read(context.Request.Headers);
            CopilotRequestContext normalizedContext = SubagentMarker.Apply(clientContext, facts.Marker);
            Dictionary<string, string> headers = InitiatorResolution.BuildResponsesContextHeaders(normalizedContext);
            using HttpResponseMessage upstream = await _dispatcher.PostAsync(
                _bearerSource,
                "responses/input_tokens",
                requestBody,
                context.RequestAborted,
                headers);
            await CopyUpstreamJsonAsync(
                upstream,
                context.Response,
                "Failed to create response input tokens",
                context.RequestAborted);
        });

    public Task HandleRetrieveAsync(HttpContext context) =>
        RunAsync(context, async () =>
        {
            string id = ResolveResponseId(context, inputItems: false);
            ResponsesResourceQuery query = ResponsesResourceQuery.ParseRetrieve(context.Request.QueryString.Value);
            if (query.Error is { } error)
            {
                throw new ProxyErrorException(error);
            }

            string relativePath = "responses/" + ResponsesResourceQuery.EncodeComponent(id);
            string queryString = query.ToRetrieveQueryString();
            if (queryString.Length > 0)
            {
                relativePath += "?" + queryString;
            }

            Dictionary<string, string> headers = BuildResourceHeaders(context);
            using HttpResponseMessage upstream = await _dispatcher.GetResourceAsync(
                _bearerSource,
                relativePath,
                headers,
                context.RequestAborted);
            await CopyUpstreamJsonAsync(
                upstream,
                context.Response,
                "Failed to get response",
                context.RequestAborted);
        });

    public Task HandleInputItemsAsync(HttpContext context) =>
        RunAsync(context, async () =>
        {
            string id = ResolveResponseId(context, inputItems: true);
            ResponsesResourceQuery query = ResponsesResourceQuery.ParseInputItems(context.Request.QueryString.Value);
            if (query.Error is { } error)
            {
                throw new ProxyErrorException(error);
            }

            string relativePath = "responses/" + ResponsesResourceQuery.EncodeComponent(id) + "/input_items";
            string queryString = query.ToInputItemsQueryString();
            if (queryString.Length > 0)
            {
                relativePath += "?" + queryString;
            }

            Dictionary<string, string> headers = BuildResourceHeaders(context);
            using HttpResponseMessage upstream = await _dispatcher.GetResourceAsync(
                _bearerSource,
                relativePath,
                headers,
                context.RequestAborted);
            await CopyUpstreamJsonAsync(
                upstream,
                context.Response,
                "Failed to get response input items",
                context.RequestAborted);
        });

    public Task HandleDeleteAsync(HttpContext context) =>
        RunAsync(context, async () =>
        {
            string id = ResolveResponseId(context, inputItems: false);
            string relativePath = "responses/" + ResponsesResourceQuery.EncodeComponent(id);
            Dictionary<string, string> headers = BuildResourceHeaders(context);
            using HttpResponseMessage upstream = await _dispatcher.DeleteResourceAsync(
                _bearerSource,
                relativePath,
                headers,
                context.RequestAborted);
            await CopyUpstreamJsonAsync(
                upstream,
                context.Response,
                "Failed to delete response",
                context.RequestAborted);
        });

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

    private static async Task RunAsync(HttpContext context, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // Client abort: the connection is gone; write nothing.
        }
        catch (Exception ex)
        {
            ProxyError? error = ProxyErrorMapping.Map(ex, context.RequestAborted.IsCancellationRequested);
            if (error is null)
            {
                return;
            }

            if (context.Response.HasStarted)
            {
                context.Abort();
                return;
            }

            await OpenAiErrorEncoder.WriteAsync(context, error);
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

    private static async Task CopyUpstreamJsonAsync(
        HttpResponseMessage upstream,
        HttpResponse response,
        string defaultError,
        CancellationToken cancellationToken)
    {
        CopyDiagnosticHeaders(upstream, response);
        if (!upstream.IsSuccessStatusCode)
        {
            throw await UpstreamFailureException.FromResponseAsync(defaultError, upstream, cancellationToken);
        }

        byte[] body = await upstream.Content.ReadAsByteArrayAsync(cancellationToken);
        JsonRewriteParseResult parsed = JsonRewriteParser.Parse(body, rejectDuplicateKeys: false);
        if (!parsed.Success)
        {
            throw new ProxyErrorException(ProxyError.Internal("upstream response body is not valid JSON"));
        }

        response.StatusCode = 200;
        response.ContentType = "application/json";
        await response.Body.WriteAsync(body, cancellationToken);
    }

    private static void CopyDiagnosticHeaders(HttpResponseMessage upstreamResponse, HttpResponse response)
    {
        foreach (KeyValuePair<string, IEnumerable<string>> header in upstreamResponse.Headers)
        {
            if (IsDiagnosticHeader(header.Key))
            {
                response.Headers[header.Key] = new StringValues(header.Value.ToArray());
            }
        }

        foreach (KeyValuePair<string, IEnumerable<string>> header in upstreamResponse.Content.Headers)
        {
            if (IsDiagnosticHeader(header.Key))
            {
                response.Headers[header.Key] = new StringValues(header.Value.ToArray());
            }
        }
    }

    private static bool IsDiagnosticHeader(string name) =>
        name.Equals("retry-after", StringComparison.OrdinalIgnoreCase)
        || name.Equals("x-github-request-id", StringComparison.OrdinalIgnoreCase)
        || name.Equals("x-request-id", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("x-ratelimit-", StringComparison.OrdinalIgnoreCase);
}
