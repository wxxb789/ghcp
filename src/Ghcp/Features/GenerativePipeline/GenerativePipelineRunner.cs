using System.IO.Pipelines;
using System.Net.Http.Headers;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.UpstreamCredentials;
using Ghcp.Kernel.Wire;
using Microsoft.Extensions.Primitives;

namespace Ghcp.Features.GenerativePipeline;

public sealed class GenerativePipelineRunner
{
    private const string ImageOnlyMessage =
        "This model only supports Images. Use /v1/images/generations or /v1/images/edits.";

    private readonly UpstreamDispatcher _dispatcher;
    private readonly IUpstreamBearerSource _bearerSource;
    private readonly ModelResolver _modelResolver;

    public GenerativePipelineRunner(
        UpstreamDispatcher dispatcher,
        IUpstreamBearerSource bearerSource,
        ModelResolver modelResolver)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(bearerSource);
        ArgumentNullException.ThrowIfNull(modelResolver);

        _dispatcher = dispatcher;
        _bearerSource = bearerSource;
        _modelResolver = modelResolver;
    }

    public async Task<PatchOutcome> ExecuteAsync(
        HttpContext context,
        ClientProtocol clientProtocol,
        ReadOnlyMemory<byte> requestBody,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        PassthroughDecision decision = PassthroughDecision.Decide(
            clientProtocol,
            [UpstreamWire.CopilotChat],
            new RequestFacts(),
            profile: null);

        if (decision.Tier != PassthroughTier.PassthroughPatched)
        {
            return await ForwardRawAsync(context, decision, requestBody, cancellationToken);
        }

        OpenAiChatValidationResult validation = OpenAiChatRequestValidator.Validate(
            requestBody,
            context.Request.ContentType);
        if (validation.Error is { } error)
        {
            throw new ProxyErrorException(error);
        }

        OpenAiChatRequestFacts chatFacts = validation.Facts!;
        ModelResolutionResult resolution = _modelResolver.Resolve(chatFacts.Model);
        if (ModelResolver.IsImageOnly(resolution.Model))
        {
            throw new ProxyErrorException(new ProxyError(
                ProxyErrorKind.InvalidRequest,
                400,
                ImageOnlyMessage,
                Param: "model"));
        }

        CopilotRequestContext clientContext = CopilotRequestContext.Read(context.Request.Headers);
        CopilotChatPatchPlan plan = CopilotChatPatchPlan.Build(chatFacts, resolution, clientContext);
        ReadOnlyMemory<byte> bodyWithoutBom = chatFacts.HadBom ? requestBody[3..] : requestBody;
        using var output = new JsonRewriteBuffer(Math.Max(256, bodyWithoutBom.Length + 64));
        JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(
            bodyWithoutBom,
            plan.RequestOps,
            chatFacts.GenericFacts,
            headers: null,
            output);
        ReadOnlyMemory<byte> requestBodyForDispatch = rewritten.Body;
        byte[]? ownedBody = rewritten.BodyChanged ? rewritten.Body.ToArray() : null;
        bool streamTrue = chatFacts.StreamTrue;

        using HttpResponseMessage upstreamResponse = await _dispatcher.PostAsync(
            _bearerSource,
            PathFor(decision.Wire),
            requestBodyForDispatch,
            cancellationToken,
            plan.Headers);

        HttpResponse response = context.Response;
        CopyDiagnosticHeaders(upstreamResponse, response);

        var effects = new List<string>(plan.Effects);
        if (!upstreamResponse.IsSuccessStatusCode)
        {
            await CopyRawResponseAsync(upstreamResponse, response, cancellationToken);
            return new PatchOutcome(ownedBody ?? rewritten.Body, plan.Headers, effects);
        }

        if (streamTrue)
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

        return new PatchOutcome(ownedBody ?? rewritten.Body, plan.Headers, effects);
    }

    private static string PathFor(UpstreamWire wire) =>
        wire switch
        {
            UpstreamWire.CopilotChat => "chat/completions",
            _ => throw new NotSupportedException($"upstream wire {wire} is not implemented"),
        };

    private async Task<PatchOutcome> ForwardRawAsync(
        HttpContext context,
        PassthroughDecision decision,
        ReadOnlyMemory<byte> requestBody,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage upstreamResponse = await _dispatcher.PostAsync(
            _bearerSource,
            PathFor(decision.Wire),
            requestBody,
            cancellationToken);

        await CopyRawResponseAsync(upstreamResponse, context.Response, cancellationToken);
        return new PatchOutcome(requestBody, new Dictionary<string, string>(), []);
    }

    private static async Task CopyRawResponseAsync(
        HttpResponseMessage upstreamResponse,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        response.StatusCode = (int)upstreamResponse.StatusCode;

        if (upstreamResponse.Content.Headers.ContentType is MediaTypeHeaderValue contentType)
        {
            response.ContentType = contentType.ToString();
        }

        await using Stream upstreamStream = await upstreamResponse.Content.ReadAsStreamAsync(cancellationToken);
        PipeReader reader = PipeReader.Create(upstreamStream);
        PipeWriter writer = response.BodyWriter;

        try
        {
            while (true)
            {
                ReadResult result = await reader.ReadAsync(cancellationToken);

                if (!result.Buffer.IsEmpty)
                {
                    foreach (ReadOnlyMemory<byte> segment in result.Buffer)
                    {
                        await writer.WriteAsync(segment, cancellationToken);
                    }

                    await writer.FlushAsync(cancellationToken);
                }

                reader.AdvanceTo(result.Buffer.End);

                if (result.IsCompleted)
                {
                    break;
                }
            }
        }
        finally
        {
            await reader.CompleteAsync();
        }
    }

    // ghcp forwards upstream diagnostics on every response; ghc-proxy copies only retry-after and only on
    // errors and sets its own x-request-id (server.ts:295). Recorded as delta chat-diagnostic-headers.
    private static void CopyDiagnosticHeaders(HttpResponseMessage upstreamResponse, HttpResponse response)
    {
        foreach (KeyValuePair<string, IEnumerable<string>> header in upstreamResponse.Headers)
        {
            if (IsDiagnosticHeader(header.Key))
            {
                response.Headers[header.Key] = new StringValues([.. header.Value]);
            }
        }
    }

    private static bool IsDiagnosticHeader(string name) =>
        name.Equals("retry-after", StringComparison.OrdinalIgnoreCase)
        || name.Equals("x-github-request-id", StringComparison.OrdinalIgnoreCase)
        || name.Equals("x-request-id", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("x-ratelimit-", StringComparison.OrdinalIgnoreCase);
}
