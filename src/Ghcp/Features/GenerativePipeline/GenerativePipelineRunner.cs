using System.Buffers;
using System.IO.Pipelines;
using System.Net.Http.Headers;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotMessagesWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Sse;
using Ghcp.Kernel.UpstreamCredentials;
using Ghcp.Kernel.Wire;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Ghcp.Features.GenerativePipeline;

public sealed partial class GenerativePipelineRunner
{
    private const string ImageOnlyMessage =
        "This model only supports Images. Use /v1/images/generations or /v1/images/edits.";

    private readonly UpstreamDispatcher _dispatcher;
    private readonly IUpstreamBearerSource _bearerSource;
    private readonly ModelResolver _modelResolver;
    private readonly ILogger<GenerativePipelineRunner>? _logger;
    private readonly bool _useFunctionApplyPatch;

    public GenerativePipelineRunner(
        UpstreamDispatcher dispatcher,
        IUpstreamBearerSource bearerSource,
        ModelResolver modelResolver,
        ILogger<GenerativePipelineRunner>? logger = null,
        ResponsesShapingOptions? shapingOptions = null)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(bearerSource);
        ArgumentNullException.ThrowIfNull(modelResolver);

        _dispatcher = dispatcher;
        _bearerSource = bearerSource;
        _modelResolver = modelResolver;
        _logger = logger;
        _useFunctionApplyPatch = shapingOptions?.UseFunctionApplyPatch ?? true;
    }

    public async Task<PatchOutcome> ExecuteAsync(
        HttpContext context,
        ClientProtocol clientProtocol,
        ReadOnlyMemory<byte> requestBody,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (clientProtocol == ClientProtocol.OpenAiChat)
        {
            return await ExecuteChatAsync(context, requestBody, cancellationToken);
        }

        if (clientProtocol == ClientProtocol.AnthropicMessages)
        {
            return await ExecuteMessagesAsync(context, requestBody, cancellationToken);
        }

        if (clientProtocol == ClientProtocol.OpenAiResponses)
        {
            return await ExecuteResponsesAsync(context, requestBody, cancellationToken);
        }

        throw new ProxyErrorException(
            new ProxyError(ProxyErrorKind.InvalidRequest, 400, "Unsupported client protocol"));
    }

    private async Task<PatchOutcome> ExecuteChatAsync(
        HttpContext context,
        ReadOnlyMemory<byte> requestBody,
        CancellationToken cancellationToken)
    {
        OpenAiChatValidationResult validation = OpenAiChatRequestValidator.Validate(
            requestBody,
            context.Request.ContentType);
        if (validation.Error is { } error)
        {
            throw new ProxyErrorException(error);
        }

        OpenAiChatRequestFacts facts = validation.Facts!;
        ModelResolutionResult resolution = _modelResolver.Resolve(facts.Model);
        RejectImageOnly(resolution);

        var profile = new ModelProfile(resolution.Model);
        PassthroughDecision decision = PassthroughDecision.Decide(
            ClientProtocol.OpenAiChat,
            [UpstreamWire.CopilotChat],
            facts.GenericFacts,
            profile);
        CopilotRequestContext clientContext = CopilotRequestContext.Read(context.Request.Headers);
        CopilotChatPatchPlan plan = CopilotChatPatchPlan.Build(facts, resolution, clientContext);
        ReadOnlyMemory<byte> bodyWithoutBom = facts.HadBom ? requestBody[3..] : requestBody;
        using var output = new JsonRewriteBuffer(Math.Max(256, bodyWithoutBom.Length + 64));
        JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(
            bodyWithoutBom,
            plan.RequestOps,
            facts.GenericFacts,
            headers: null,
            output);
        ReadOnlyMemory<byte> requestBodyForDispatch = rewritten.Body;
        byte[]? ownedBody = rewritten.BodyChanged ? rewritten.Body.ToArray() : null;

        HttpResponse response = context.Response;
        using HttpResponseMessage upstreamResponse = await _dispatcher.PostAsync(
            _bearerSource,
            PathFor(decision.Wire),
            requestBodyForDispatch,
            cancellationToken,
            plan.Headers);
        CopyDiagnosticHeaders(upstreamResponse, response);

        if (!upstreamResponse.IsSuccessStatusCode)
        {
            throw await UpstreamFailureException.FromResponseAsync(
                "Failed to create chat completions",
                upstreamResponse,
                cancellationToken);
        }

        var effects = new List<string>(plan.Effects);
        if (facts.StreamTrue)
        {
            await using Stream upstreamStream = await upstreamResponse.Content.ReadAsStreamAsync(cancellationToken);
            bool unprojectable = await CopilotChatResponseShaper.WriteStreamAsync(response, upstreamStream, cancellationToken);
            if (unprojectable)
            {
                effects.Add("stream_frame_unprojectable");
            }
        }
        else
        {
            byte[] upstreamBody = await upstreamResponse.Content.ReadAsByteArrayAsync(cancellationToken);
            await CopilotChatResponseShaper.WriteNonStreamAsync(response, upstreamBody, cancellationToken);
        }

        return new PatchOutcome(ownedBody ?? rewritten.Body, plan.Headers, effects, decision);
    }

    private async Task<PatchOutcome> ExecuteMessagesAsync(
        HttpContext context,
        ReadOnlyMemory<byte> requestBody,
        CancellationToken cancellationToken)
    {
        AnthropicMessagesValidationResult validation = AnthropicMessagesRequestValidator.Validate(
            requestBody,
            context.Request.ContentType,
            acceptToolReference: false);
        if (validation.Error is { } error)
        {
            throw new ProxyErrorException(error);
        }

        AnthropicMessagesRequestFacts facts = validation.Facts!;
        ModelResolutionResult resolution = _modelResolver.Resolve(facts.Model, ModelResolutionScope.Messages);
        RejectImageOnly(resolution);

        var profile = new ModelProfile(resolution.Model);
        PassthroughDecision decision = PassthroughDecision.Decide(
            ClientProtocol.AnthropicMessages,
            [UpstreamWire.CopilotMessages],
            facts.GenericFacts,
            profile);
        if (decision.Rejection is { } rejection)
        {
            throw new ProxyErrorException(rejection);
        }

        string? betaHeader = context.Request.Headers.TryGetValue("anthropic-beta", out StringValues betaValues)
            ? betaValues.ToString()
            : null;
        CopilotRequestContext clientContext = CopilotRequestContext.Read(context.Request.Headers);
        CopilotMessagesPatchPlan plan = CopilotMessagesPatchPlan.Build(
            facts,
            resolution,
            profile,
            clientContext,
            betaHeader);
        LogPlanWarnings(plan);

        ReadOnlyMemory<byte> bodyWithoutBom = facts.HadBom ? requestBody[3..] : requestBody;
        using var output = new JsonRewriteBuffer(Math.Max(256, bodyWithoutBom.Length + 64));
        JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(
            bodyWithoutBom,
            plan.RequestOps,
            facts.GenericFacts,
            headers: null,
            output);
        ReadOnlyMemory<byte> requestBodyForDispatch = rewritten.Body;
        byte[]? ownedBody = rewritten.BodyChanged ? rewritten.Body.ToArray() : null;

        HttpResponse response = context.Response;
        using HttpResponseMessage upstreamResponse = await _dispatcher.PostAsync(
            _bearerSource,
            PathFor(decision.Wire),
            requestBodyForDispatch,
            cancellationToken,
            plan.Headers);
        CopyDiagnosticHeaders(upstreamResponse, response);

        if (!upstreamResponse.IsSuccessStatusCode)
        {
            throw await UpstreamFailureException.FromResponseAsync(
                "Failed to create messages",
                upstreamResponse,
                cancellationToken);
        }

        var effects = new List<string>(plan.Effects);
        if (facts.StreamTrue)
        {
            await WriteMessagesStreamAsync(upstreamResponse, response, effects, cancellationToken);
        }
        else
        {
            byte[] upstreamBody = await upstreamResponse.Content.ReadAsByteArrayAsync(cancellationToken);
            JsonRewriteParseResult parsed = JsonRewriteParser.Parse(upstreamBody, rejectDuplicateKeys: false);
            if (!parsed.Success)
            {
                throw new ProxyErrorException(ProxyError.Internal("upstream response body is not valid JSON"));
            }

            response.StatusCode = 200;
            response.ContentType = "application/json";
            await response.Body.WriteAsync(upstreamBody, cancellationToken);
        }

        return new PatchOutcome(ownedBody ?? rewritten.Body, plan.Headers, effects, decision);
    }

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

    private static void RejectImageOnly(ModelResolutionResult resolution)
    {
        if (ModelResolver.IsImageOnly(resolution.Model))
        {
            throw new ProxyErrorException(new ProxyError(
                ProxyErrorKind.InvalidRequest,
                400,
                ImageOnlyMessage,
                Param: "model"));
        }
    }

    private static string PathFor(UpstreamWire wire) =>
        wire switch
        {
            UpstreamWire.CopilotChat => "chat/completions",
            UpstreamWire.CopilotMessages => "v1/messages",
            UpstreamWire.CopilotResponses => "responses",
            _ => throw new NotSupportedException($"upstream wire {wire} is not implemented"),
        };

    private static async Task WriteMessagesStreamAsync(
        HttpResponseMessage upstreamResponse,
        HttpResponse response,
        List<string> effects,
        CancellationToken cancellationToken)
    {
        await using Stream upstreamStream = await upstreamResponse.Content.ReadAsStreamAsync(cancellationToken);
        response.StatusCode = 200;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";

        PipeReader reader = PipeReader.Create(upstreamStream);
        PipeWriter writer = response.BodyWriter;
        var frameReader = new SseFrameReader(SseFieldRule.FetchEventStream);

        try
        {
            while (true)
            {
                ReadResult result;
                try
                {
                    result = await reader.ReadAsync(cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception)
                {
                    effects.Add("stream_upstream_failed");
                    return;
                }

                ReadOnlySequence<byte> buffer = result.Buffer;
                bool wroteFrame = false;
                SequencePosition consumedPosition;
                {
                    var sequenceReader = new SequenceReader<byte>(buffer);
                    while (frameReader.TryRead(ref sequenceReader, out SseFrame frame, result.IsCompleted))
                    {
                        CopilotMessagesFrameWriter.WriteFrame(writer, frame);
                        wroteFrame = true;
                    }

                    consumedPosition = buffer.GetPosition(sequenceReader.Consumed);
                }

                reader.AdvanceTo(consumedPosition, buffer.End);

                if (wroteFrame)
                {
                    await writer.FlushAsync(cancellationToken);
                }

                if (result.IsCompleted)
                {
                    break;
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
        finally
        {
            frameReader.Dispose();
            await reader.CompleteAsync();
        }
    }

    // ghcp forwards upstream diagnostics on every response; ghc-proxy copies only retry-after and only
    // on errors and sets its own x-request-id (server.ts:295). Recorded as delta diagnostic-headers.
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
