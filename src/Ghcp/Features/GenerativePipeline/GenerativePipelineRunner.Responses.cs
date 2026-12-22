using System.Buffers;
using System.IO.Pipelines;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.OpenAiResponsesProtocol;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Sse;
using Ghcp.Kernel.Wire;
using SelectedWire = Ghcp.Features.WireSelection.WireSelection;

namespace Ghcp.Features.GenerativePipeline;

public sealed partial class GenerativePipelineRunner
{
    private async Task<PatchOutcome> ExecuteResponsesAsync(
        HttpContext context,
        RequestBufferLease lease,
        CancellationToken cancellationToken)
    {
        ReadOnlyMemory<byte> requestBody = lease.Memory;
        OpenAiResponsesValidationResult validation = OpenAiResponsesRequestValidator.Validate(
            requestBody,
            context.Request.ContentType,
            _useFunctionApplyPatch);
        if (validation.Error is { } error)
        {
            throw new ProxyErrorException(error);
        }

        OpenAiResponsesRequestFacts facts = validation.Facts!;
        ModelResolutionResult resolution = _modelResolver.Resolve(facts.Model, ModelResolutionScope.Responses);
        var profile = new ModelProfile(resolution.Model, resolution.Reason);
        SelectedWire selection = WireSelector.Select(
            ClientProtocol.OpenAiResponses,
            facts.GenericFacts,
            profile);
        CopilotRequestContext clientContext = CopilotRequestContext.Read(context.Request.Headers);
        CopilotResponsesPatchPlan plan = CopilotResponsesPatchPlan.Build(
            facts,
            resolution,
            profile,
            clientContext);
        if (selection.Rejection is { } rejection)
        {
            throw new ProxyErrorException(rejection);
        }

        ReadOnlyMemory<byte> bodyWithoutBom = facts.HadBom ? requestBody[3..] : requestBody;
        using var output = new JsonRewriteBuffer(Math.Max(256, bodyWithoutBom.Length + 64));
        JsonRewriteResult rewritten = JsonStreamRewriter.RewriteInto(
            bodyWithoutBom,
            plan.RequestOps,
            facts.GenericFacts,
            headers: null,
            output);

        ReadOnlyMemory<byte> transportBody = rewritten.BodyChanged
            ? rewritten.Body
            : lease.TransportMemory(facts.HadBom ? 3 : 0);
        HttpResponse response = context.Response;
        using HttpResponseMessage upstreamResponse = await _dispatcher.PostAsync(
            _bearerSource,
            "responses",
            transportBody,
            cancellationToken,
            plan.Headers);
        CopyDiagnosticHeaders(upstreamResponse, response);

        if (!upstreamResponse.IsSuccessStatusCode)
        {
            throw await UpstreamFailureException.FromResponseAsync(
                "Failed to create responses",
                upstreamResponse,
                cancellationToken);
        }

        var effects = new List<string>(plan.Effects);
        PatchTerminal terminal;
        if (facts.StreamTrue)
        {
            terminal = await WriteResponsesStreamAsync(upstreamResponse, response, effects, cancellationToken);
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
            terminal = ResponsesTerminalObserver.ObserveNonStream(parsed.Root);
        }

        return new PatchOutcome(plan.Headers, effects, selection)
        {
            Terminal = terminal,
        };
    }

    private static async Task<PatchTerminal> WriteResponsesStreamAsync(
        HttpResponseMessage upstreamResponse,
        HttpResponse response,
        List<string> effects,
        CancellationToken cancellationToken)
    {
        await using Stream upstreamStream = await upstreamResponse.Content.ReadAsStreamAsync(cancellationToken);
        PipeReader reader = PipeReader.Create(upstreamStream);
        PipeWriter writer = response.BodyWriter;
        var frameReader = new SseFrameReader(SseFieldRule.FetchEventStream);
        var pipeline = new ResponsesStreamFramePipeline();
        bool headersStarted = false;
        bool clientAborted = false;
        bool upstreamFailed = false;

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
                    clientAborted = true;
                    break;
                }
                catch (Exception)
                {
                    upstreamFailed = true;
                    effects.Add("stream_upstream_failed");
                    break;
                }

                ReadOnlySequence<byte> buffer = result.Buffer;
                bool wroteFrame = false;
                SequencePosition consumedPosition;
                {
                    var sequenceReader = new SequenceReader<byte>(buffer);
                    while (frameReader.TryRead(ref sequenceReader, out SseFrame frame, result.IsCompleted))
                    {
                        if (!headersStarted)
                        {
                            response.StatusCode = 200;
                            response.ContentType = "text/event-stream";
                            response.Headers.CacheControl = "no-cache";
                            headersStarted = true;
                        }

                        pipeline.WriteFrame(writer, in frame);

                        wroteFrame = true;
                    }

                    consumedPosition = buffer.GetPosition(sequenceReader.Consumed);
                }

                reader.AdvanceTo(consumedPosition, buffer.End);

                if (wroteFrame)
                {
                    try
                    {
                        FlushResult flushResult = await writer.FlushAsync(cancellationToken);
                        if (flushResult.IsCanceled || flushResult.IsCompleted)
                        {
                            clientAborted = true;
                            break;
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        clientAborted = true;
                        break;
                    }
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    clientAborted = true;
                    break;
                }

                if (result.IsCompleted)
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

        if (!headersStarted)
        {
            response.StatusCode = 200;
        }

        return pipeline.Complete(clientAborted, upstreamFailed);
    }
}
