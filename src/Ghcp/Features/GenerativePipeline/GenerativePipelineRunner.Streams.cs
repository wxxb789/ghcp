using System.Buffers;
using System.IO.Pipelines;
using System.Net.Sockets;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotMessagesWire;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Sse;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.GenerativePipeline;

public sealed partial class GenerativePipelineRunner
{
    private static readonly StreamPipeReaderOptions UpstreamReaderOptions = new(leaveOpen: true);

    private static async Task<PatchTerminal> WriteGenerationJsonAsync(
        ClientProtocol protocol,
        GenerationOutput output,
        UpstreamExchange exchange,
        HttpResponse response,
        List<string> effects,
        OverloadFallbackModelDisclosure? disclosure,
        CancellationToken clientAbort)
    {
        if (protocol == ClientProtocol.AnthropicMessages && output == GenerationOutput.TranslatedMessages)
        {
            byte[] translated = await ReadBodyBytesAsync(exchange, clientAbort);
            exchange.Token.ThrowIfCancellationRequested();
            ConversationResponse result = CopilotChatResponseDecoder.Decode(translated, effects);
            if (disclosure is not null)
            {
                result = result with { ServedModel = ConversationText.FromOwned(disclosure.Model) };
            }

            var encoded = new ArrayBufferWriter<byte>(Math.Max(256, translated.Length));
            AnthropicMessagesResponseEncoder.Write(encoded, result);
            exchange.Token.ThrowIfCancellationRequested();
            CopyDiagnosticHeaders(exchange.Response, response);
            response.StatusCode = 200;
            response.ContentType = "application/json";
            await response.Body.WriteAsync(encoded.WrittenMemory, clientAbort);
            return PatchTerminal.None;
        }

        ReadOnlyMemory<byte> body = await ReadBodyBytesAsync(exchange, clientAbort);
        exchange.Token.ThrowIfCancellationRequested();
        PatchTerminal terminal = PatchTerminal.None;
        if (protocol == ClientProtocol.OpenAiChat)
        {
            if (!CopilotChatResponseShaper.TryShapeNonStream(body, out ReadOnlyMemory<byte> shaped, out string? error))
            {
                exchange.Token.ThrowIfCancellationRequested();
                await CopilotChatResponseShaper.WriteErrorAsync(response, error, clientAbort);
                return PatchTerminal.None;
            }

            body = disclosure?.RewriteJson(shaped) ?? shaped;
        }
        else
        {
            JsonRewriteParseResult parsed = JsonRewriteParser.Parse(body, rejectDuplicateKeys: false);
            if (!parsed.Success)
            {
                // The deadline may have expired while the body was projected: a local 500 must
                // not replace the timeout.
                exchange.Token.ThrowIfCancellationRequested();
                throw new ProxyErrorException(ProxyError.Internal("upstream response body is not valid JSON"));
            }

            if (protocol == ClientProtocol.OpenAiResponses)
            {
                terminal = ResponsesTerminalObserver.ObserveNonStream(parsed.Root);
            }

            body = disclosure?.RewriteJson(body, parsed) ?? body;
        }

        exchange.Token.ThrowIfCancellationRequested();
        CopyDiagnosticHeaders(exchange.Response, response);
        response.StatusCode = 200;
        response.ContentType = "application/json";
        await response.Body.WriteAsync(body, clientAbort);
        return terminal;
    }

    private static async Task<byte[]> ReadBodyBytesAsync(UpstreamExchange exchange, CancellationToken clientAbort)
    {
        try
        {
            return await exchange.Response.Content.ReadAsByteArrayAsync(exchange.Token);
        }
        catch (Exception error) when (error is IOException or HttpRequestException
                or SocketException { SocketErrorCode: SocketError.OperationAborted or SocketError.Interrupted }
            && exchange.Token.IsCancellationRequested
            && !clientAbort.IsCancellationRequested)
        {
            throw new OperationCanceledException(error.Message, error, exchange.Token);
        }
    }

    private static async Task<PatchTerminal> WriteGenerationStreamAsync(
        ClientProtocol protocol,
        GenerationOutput output,
        UpstreamExchange exchange,
        HttpResponse response,
        List<string> effects,
        OverloadFallbackModelDisclosure? disclosure,
        CancellationToken clientAbort)
    {
        CancellationToken token = exchange.Token;
        var deadlineAbort = new SseOutput.DeadlineAbort(response);
        try
        {
            if (protocol == ClientProtocol.AnthropicMessages && output == GenerationOutput.TranslatedMessages)
            {
                return await WriteTranslatedMessagesStreamAsync(
                    exchange,
                    response,
                    effects,
                    disclosure,
                    deadlineAbort,
                    token,
                    clientAbort);
            }

            Stream upstream = await exchange.Response.Content.ReadAsStreamAsync(token);
            switch (protocol)
            {
                case ClientProtocol.OpenAiChat:
                    if (await CopilotChatResponseShaper.WriteStreamAsync(
                            response, upstream, deadlineAbort,
                            disclosure is null ? null : disclosure.RewriteData, token, clientAbort))
                    {
                        effects.Add("stream_frame_unprojectable");
                    }

                    token.ThrowIfCancellationRequested();
                    break;
                case ClientProtocol.AnthropicMessages:
                    await WriteMessagesStreamAsync(upstream, response, effects, disclosure, deadlineAbort, token, clientAbort);
                    break;
                case ClientProtocol.OpenAiResponses:
                    return await WriteResponsesStreamAsync(
                        upstream, response, effects, disclosure, deadlineAbort, token, clientAbort);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or HttpRequestException)
        {
            // A server-side deadline abort also cancels RequestAborted, so the flag decides here.
            if (!clientAbort.IsCancellationRequested || deadlineAbort.Requested)
            {
                effects.Add("stream_upstream_failed");
            }
        }
        finally
        {
            deadlineAbort.AbortIfRequested();
        }

        return PatchTerminal.None;
    }

    private static async Task<PatchTerminal> WriteTranslatedMessagesStreamAsync(
        UpstreamExchange exchange,
        HttpResponse response,
        List<string> effects,
        OverloadFallbackModelDisclosure? disclosure,
        SseOutput.DeadlineAbort deadlineAbort,
        CancellationToken token,
        CancellationToken clientAbort)
    {
        PipeWriter output = response.BodyWriter;
        using var encoder = new AnthropicMessagesStreamEncoder(output);
        bool emitted = false;
        bool failed = await CopilotChatSseDecoder.DecodeAsync(
            ct => exchange.Response.Content.ReadAsStreamAsync(ct),
            item =>
            {
                if (!emitted)
                {
                    emitted = true;
                    response.StatusCode = 200;
                    response.ContentType = "text/event-stream";
                    response.Headers.CacheControl = "no-cache";
                }

                if (disclosure is not null && item.Kind == ConversationStreamEventKind.ResponseStarted)
                {
                    item = new ConversationStreamEvent.ResponseStartedEvent(
                        item.Id!.Value,
                        ConversationText.FromOwned(disclosure.Model),
                        item.Usage);
                }

                encoder.Write(item);
            },
            _ => SseOutput.FlushAsync(output, deadlineAbort, clientAbort, token),
            token,
            effects.Add);
        if (!emitted)
        {
            response.StatusCode = 200;
        }

        if ((!clientAbort.IsCancellationRequested || deadlineAbort.Requested) && (failed || token.IsCancellationRequested))
        {
            effects.Add("stream_upstream_failed");
        }

        return PatchTerminal.None;
    }

    private static async Task WriteMessagesStreamAsync(
        Stream upstream,
        HttpResponse response,
        List<string> effects,
        OverloadFallbackModelDisclosure? disclosure,
        SseOutput.DeadlineAbort deadlineAbort,
        CancellationToken token,
        CancellationToken clientAbort)
    {
        response.StatusCode = 200;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";

        PipeReader reader = PipeReader.Create(upstream, UpstreamReaderOptions);
        PipeWriter writer = response.BodyWriter;
        using var frameReader = new SseFrameReader(SseFieldRule.FetchEventStream);
        try
        {
            while (true)
            {
                ReadResult result;
                try
                {
                    result = await reader.ReadAsync(token);
                }
                catch (Exception)
                {
                    if (!clientAbort.IsCancellationRequested || deadlineAbort.Requested)
                    {
                        effects.Add("stream_upstream_failed");
                    }

                    return;
                }

                if (result.IsCanceled || clientAbort.IsCancellationRequested)
                {
                    reader.AdvanceTo(result.Buffer.Start, result.Buffer.End);
                    if (!clientAbort.IsCancellationRequested || deadlineAbort.Requested)
                    {
                        effects.Add("stream_upstream_failed");
                    }

                    return;
                }

                ReadOnlySequence<byte> buffer = result.Buffer;
                bool wroteFrame = false;
                SequencePosition consumed;
                {
                    var sequenceReader = new SequenceReader<byte>(buffer);
                    while (frameReader.TryRead(ref sequenceReader, out SseFrame frame, result.IsCompleted))
                    {
                        CopilotMessagesFrameWriter.WriteFrame(
                            writer,
                            frame.Event,
                            disclosure?.RewriteData(frame.Data) ?? frame.Data);
                        wroteFrame = true;
                    }

                    consumed = sequenceReader.Position;
                }

                reader.AdvanceTo(consumed, buffer.End);
                if (wroteFrame)
                {
                    FlushResult flush = await SseOutput.FlushAsync(writer, deadlineAbort, clientAbort, token);
                    if (flush.IsCanceled || flush.IsCompleted || token.IsCancellationRequested)
                    {
                        token.ThrowIfCancellationRequested();
                        return;
                    }
                }

                if (result.IsCompleted)
                {
                    break;
                }

                token.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            await reader.CompleteAsync();
        }
    }
}
