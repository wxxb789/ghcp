using System.Buffers;
using System.IO.Pipelines;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotMessagesWire;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelResolution;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.WireSelection;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Sse;
using Microsoft.Extensions.Primitives;
using SelectedWire = Ghcp.Features.WireSelection.WireSelection;

namespace Ghcp.Features.GenerativePipeline;

public sealed partial class GenerativePipelineRunner
{
    private async Task<PatchOutcome> ExecuteMessagesAsync(
        HttpContext context,
        RequestBufferLease lease,
        CancellationToken cancellationToken)
    {
        ReadOnlyMemory<byte> requestBody = lease.Memory;
        AnthropicMessagesValidationResult validation = MessagesClient.Validate(requestBody, context.Request.ContentType);
        if (validation.Error is { } error)
        {
            throw new ProxyErrorException(error);
        }

        AnthropicMessagesRequestFacts facts = validation.Facts!;
        ModelResolutionResult resolution = _modelResolver.Resolve(facts.Model, ModelResolutionScope.Messages);
        var profile = new ModelProfile(resolution.Model, resolution.Reason);
        SelectedWire selection = WireSelector.Select(MessagesClient.Protocol, facts.GenericFacts, profile);
        if (selection.Rejection is { } rejection)
        {
            throw new ProxyErrorException(rejection);
        }

        CopilotRequestContext clientContext = CopilotRequestContext.Read(context.Request.Headers);
        if (selection.Decision.Tier == PassthroughTier.Translated)
        {
            ConversationRequest request = MessagesClient.Decode(lease, facts, resolution.ResolvedModel, clientContext);
            try
            {
                return await ExecuteTranslatedMessagesAsync(context.Response, request, selection, cancellationToken);
            }
            catch (ConversationTranslationException exception)
            {
                throw new ProxyErrorException(MessagesClient.MapTranslationFailure(exception));
            }
        }

        string? betaHeader = context.Request.Headers.TryGetValue("anthropic-beta", out StringValues betaValues)
            ? betaValues.ToString()
            : null;
        CopilotMessagesPatchPlan plan = MessagesWire.BuildPassthrough(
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
        ReadOnlyMemory<byte> transportBody = rewritten.BodyChanged
            ? rewritten.Body
            : lease.TransportMemory(facts.HadBom ? 3 : 0);
        HttpResponse response = context.Response;
        using HttpResponseMessage upstreamResponse = await _dispatcher.PostAsync(
            _bearerSource,
            MessagesWire.Path,
            transportBody,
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

        return new PatchOutcome(plan.Headers, effects, selection);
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

    private async Task<PatchOutcome> ExecuteTranslatedMessagesAsync(
        HttpResponse response,
        ConversationRequest request,
        SelectedWire selection,
        CancellationToken cancellationToken)
    {
        CopilotChatEncodedRequest encoded = ChatWire.Encode(request);
        using HttpResponseMessage upstreamResponse = await _dispatcher.PostAsync(
            _bearerSource, ChatWire.Path, encoded.Body, cancellationToken, encoded.Headers);
        CopyDiagnosticHeaders(upstreamResponse, response);

        if (!upstreamResponse.IsSuccessStatusCode)
        {
            throw await UpstreamFailureException.FromResponseAsync(
                "Failed to create chat completions", upstreamResponse, cancellationToken);
        }

        var effects = new List<string>(encoded.Effects);
        if (request.Streaming.Stream == true)
        {
            if (await WriteTranslatedMessagesStreamAsync(upstreamResponse, response, effects, cancellationToken))
            {
                effects.Add("stream_upstream_failed");
            }
        }
        else
        {
            byte[] bytes = await upstreamResponse.Content.ReadAsByteArrayAsync(cancellationToken);
            ConversationResponse result = CopilotChatResponseDecoder.Decode(bytes, effects);
            response.StatusCode = 200;
            response.ContentType = "application/json";
            AnthropicMessagesResponseEncoder.Write(response.BodyWriter, result);
            await response.BodyWriter.FlushAsync(cancellationToken);
        }

        return new PatchOutcome(encoded.Headers, effects, selection);
    }

    private static async Task<bool> WriteTranslatedMessagesStreamAsync(
        HttpResponseMessage upstreamResponse,
        HttpResponse response,
        List<string> effects,
        CancellationToken cancellationToken)
    {
        PipeWriter output = response.BodyWriter;
        using var encoder = new AnthropicMessagesStreamEncoder(output);
        bool emitted = false;
        return await CopilotChatSseDecoder.DecodeAsync(
            ct => upstreamResponse.Content.ReadAsStreamAsync(ct),
            item =>
            {
                if (!emitted)
                {
                    emitted = true;
                    response.StatusCode = 200;
                    response.ContentType = "text/event-stream";
                    response.Headers.CacheControl = "no-cache";
                }

                encoder.Write(item);
            },
            async ct => { await output.FlushAsync(ct); },
            cancellationToken,
            effects.Add);
    }
}
