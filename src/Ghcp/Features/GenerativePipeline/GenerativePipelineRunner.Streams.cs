using System.Buffers;
using System.IO.Pipelines;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ghcp.Features.AnthropicMessagesProtocol;
using Ghcp.Features.CopilotChatWire;
using Ghcp.Features.CopilotMessagesWire;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Features.OpenAiChatProtocol;
using Ghcp.Features.OpenAiResponsesProtocol;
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
        OpenAiResponsesBridgeContext? bridgeContext,
        OpenAiChatResponseContext? chatContext,
        UpstreamExchange exchange,
        HttpResponse response,
        List<string> effects,
        OverloadFallbackModelDisclosure? disclosure,
        CancellationToken clientAbort,
        ResponsesEmulatorPlanContext? emulator = null)
    {
        if (protocol == ClientProtocol.OpenAiResponses && output == GenerationOutput.TranslatedResponsesBridge)
        {
            byte[] translated = await ReadBodyBytesAsync(exchange, clientAbort);
            exchange.Token.ThrowIfCancellationRequested();
            ConversationResponse decoded;
            try
            {
                decoded = CopilotChatBridgeDecoder.Decode(
                    translated,
                    effects.Add,
                    bridgeContext!.OutputCharLimit,
                    bridgeContext.RequestModel);
            }
            catch (ProxyErrorException error) when (exchange.Token.IsCancellationRequested)
            {
                throw new OperationCanceledException(error.Message, error, exchange.Token);
            }

            byte[] encoded = ResponsesClient.EncodeResponse(
                decoded,
                bridgeContext!,
                disclosure?.Model,
                timeProvider: null,
                emulator?.Decoration,
                emulator is null ? null : bytes => PersistEmulatorBytes(emulator, bytes));
            exchange.Token.ThrowIfCancellationRequested();
            UpstreamFailureException.CopyDiagnosticHeaders(exchange.Response, response);
            response.StatusCode = 200;
            response.ContentType = "application/json";
            await response.Body.WriteAsync(encoded, clientAbort);
            return PatchTerminal.None;
        }

        if (protocol == ClientProtocol.AnthropicMessages
            && output is GenerationOutput.TranslatedMessages or GenerationOutput.TranslatedMessagesResponses)
        {
            byte[] translated = await ReadBodyBytesAsync(exchange, clientAbort);
            exchange.Token.ThrowIfCancellationRequested();
            ConversationResponse result;
            try
            {
                result = output == GenerationOutput.TranslatedMessages
                    ? CopilotChatResponseDecoder.Decode(translated, effects)
                    : CopilotResponsesResponseDecoder.Decode(translated, effects);
            }
            catch (ProxyErrorException error) when (exchange.Token.IsCancellationRequested)
            {
                // A decode failure that raced the deadline reports the timeout, never the local
                // 500/502 the malformed body would otherwise produce.
                throw new OperationCanceledException(error.Message, error, exchange.Token);
            }

            if (disclosure is not null)
            {
                result = result with { ServedModel = ConversationText.FromOwned(disclosure.Model) };
            }

            var encoded = new ArrayBufferWriter<byte>(Math.Max(256, translated.Length));
            AnthropicMessagesResponseEncoder.Write(encoded, result);
            exchange.Token.ThrowIfCancellationRequested();
            UpstreamFailureException.CopyDiagnosticHeaders(exchange.Response, response);
            response.StatusCode = 200;
            response.ContentType = "application/json";
            await response.Body.WriteAsync(encoded.WrittenMemory, clientAbort);
            return PatchTerminal.None;
        }

        if (protocol == ClientProtocol.OpenAiChat
            && output is GenerationOutput.TranslatedChatResponses or GenerationOutput.TranslatedChatMessages)
        {
            byte[] translated = await ReadBodyBytesAsync(exchange, clientAbort);
            exchange.Token.ThrowIfCancellationRequested();
            ConversationResponse result;
            try
            {
                result = output == GenerationOutput.TranslatedChatResponses
                    ? CopilotResponsesResponseDecoder.Decode(translated, effects, ClientProtocol.OpenAiChat)
                    : CopilotMessagesResponseDecoder.Decode(translated, effects);
            }
            catch (ProxyErrorException error) when (exchange.Token.IsCancellationRequested)
            {
                throw new OperationCanceledException(error.Message, error, exchange.Token);
            }

            byte[] encoded = ChatClient.EncodeResponse(
                result,
                chatContext ?? new OpenAiChatResponseContext(false),
                disclosure?.Model);
            exchange.Token.ThrowIfCancellationRequested();
            UpstreamFailureException.CopyDiagnosticHeaders(exchange.Response, response);
            response.StatusCode = 200;
            response.ContentType = "application/json";
            await response.Body.WriteAsync(encoded, clientAbort);
            return PatchTerminal.None;
        }

        if (protocol == ClientProtocol.OpenAiResponses && output == GenerationOutput.TranslatedResponsesMessages)
        {
            byte[] translated = await ReadBodyBytesAsync(exchange, clientAbort);
            exchange.Token.ThrowIfCancellationRequested();
            ConversationResponse result;
            try
            {
                result = CopilotMessagesResponseDecoder.Decode(translated, effects);
            }
            catch (ProxyErrorException error) when (exchange.Token.IsCancellationRequested)
            {
                throw new OperationCanceledException(error.Message, error, exchange.Token);
            }

            byte[] encoded = ResponsesClient.EncodeResponse(
                result,
                bridgeContext!,
                disclosure?.Model,
                timeProvider: null,
                emulator?.Decoration,
                emulator is null ? null : bytes => PersistEmulatorBytes(emulator, bytes));
            exchange.Token.ThrowIfCancellationRequested();
            UpstreamFailureException.CopyDiagnosticHeaders(exchange.Response, response);
            response.StatusCode = 200;
            response.ContentType = "application/json";
            await response.Body.WriteAsync(encoded, clientAbort);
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

            if (protocol == ClientProtocol.OpenAiResponses
                && output == GenerationOutput.TranslatedResponsesEmulator
                && emulator is not null
                && JsonNode.Parse(body.Span, documentOptions: new JsonDocumentOptions { MaxDepth = 1024 }) is JsonObject upstreamObject)
            {
                JsonObject decorated = emulator.Decoration.Decorate(upstreamObject);
                PersistEmulatorJson(emulator, decorated);
                body = Encoding.UTF8.GetBytes(decorated.ToJsonString());
            }
            else
            {
                body = disclosure?.RewriteJson(body, parsed) ?? body;
            }
        }

        exchange.Token.ThrowIfCancellationRequested();
        UpstreamFailureException.CopyDiagnosticHeaders(exchange.Response, response);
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
        catch (Exception error) when (error is IOException or HttpRequestException or ObjectDisposedException or SocketException
            && exchange.Token.IsCancellationRequested
            && !clientAbort.IsCancellationRequested)
        {
            throw new OperationCanceledException(error.Message, error, exchange.Token);
        }
    }

    private static async Task<PatchTerminal> WriteGenerationStreamAsync(
        ClientProtocol protocol,
        GenerationOutput output,
        OpenAiResponsesBridgeContext? bridgeContext,
        OpenAiChatResponseContext? chatContext,
        UpstreamExchange exchange,
        HttpResponse response,
        List<string> effects,
        OverloadFallbackModelDisclosure? disclosure,
        CancellationToken clientAbort,
        ResponsesEmulatorPlanContext? emulator = null)
    {
        CancellationToken token = exchange.Token;
        var deadlineAbort = new SseOutput.DeadlineAbort(response);
        try
        {
            if (protocol == ClientProtocol.OpenAiResponses && output == GenerationOutput.TranslatedResponsesBridge)
            {
                return await WriteTranslatedResponsesBridgeStreamAsync(
                    exchange,
                    response,
                    effects,
                    disclosure,
                    bridgeContext!,
                    deadlineAbort,
                    token,
                    clientAbort,
                    emulator);
            }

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

            if (protocol == ClientProtocol.AnthropicMessages && output == GenerationOutput.TranslatedMessagesResponses)
            {
                return await WriteTranslatedResponsesStreamAsync(
                    exchange,
                    response,
                    effects,
                    disclosure,
                    deadlineAbort,
                    token,
                    clientAbort);
            }

            if (protocol == ClientProtocol.OpenAiChat
                && output is GenerationOutput.TranslatedChatResponses or GenerationOutput.TranslatedChatMessages)
            {
                return await WriteTranslatedChatStreamAsync(
                    exchange,
                    response,
                    effects,
                    disclosure,
                    chatContext ?? new OpenAiChatResponseContext(false),
                    output == GenerationOutput.TranslatedChatResponses,
                    deadlineAbort,
                    token,
                    clientAbort);
            }

            if (protocol == ClientProtocol.OpenAiResponses && output == GenerationOutput.TranslatedResponsesMessages)
            {
                return await WriteTranslatedMessagesResponsesStreamAsync(
                    exchange,
                    response,
                    effects,
                    disclosure,
                    bridgeContext!,
                    deadlineAbort,
                    token,
                    clientAbort,
                    emulator);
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

                    break;
                case ClientProtocol.AnthropicMessages:
                    await WriteMessagesStreamAsync(upstream, response, effects, disclosure, deadlineAbort, token, clientAbort);
                    break;
                case ClientProtocol.OpenAiResponses:
                    return await WriteResponsesStreamAsync(
                        upstream, response, effects, disclosure, deadlineAbort, token, clientAbort, emulator);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or HttpRequestException
                or SocketException or ObjectDisposedException)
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
            effects.Add,
            // The upstream response already ended cleanly, so the terminal frame is only the
            // client's to interrupt; a deadline that expired while EOF was confirmed cannot
            // truncate a message_stop the upstream's stop reason already validated.
            flushFinal: () => SseOutput.FlushEndAsync(output, clientAbort));
        if (!emitted)
        {
            response.StatusCode = 200;
        }

        // A decoder that finished on its own end of stream is not an upstream failure, even when
        // the deadline fires just after the final frame; only a delivered failure or an aborted
        // flush counts.
        if (failed || deadlineAbort.Requested)
        {
            effects.Add("stream_upstream_failed");
        }

        return PatchTerminal.None;
    }

    private static async Task<PatchTerminal> WriteTranslatedResponsesStreamAsync(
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
        PatchTerminal terminal = PatchTerminal.None;
        bool failed = await CopilotResponsesSseDecoder.DecodeAsync(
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
            // The upstream's own terminal event already framed the end of the message, so only the
            // client may interrupt that final flush.
            flushFinal: () => SseOutput.FlushEndAsync(output, clientAbort),
            observeTerminal: observed => terminal = observed);
        if (!emitted)
        {
            response.StatusCode = 200;
        }

        if (failed || deadlineAbort.Requested)
        {
            effects.Add("stream_upstream_failed");
        }

        return terminal;
    }

    private static async Task<PatchTerminal> WriteTranslatedResponsesBridgeStreamAsync(
        UpstreamExchange exchange,
        HttpResponse response,
        List<string> effects,
        OverloadFallbackModelDisclosure? disclosure,
        OpenAiResponsesBridgeContext bridgeContext,
        SseOutput.DeadlineAbort deadlineAbort,
        CancellationToken token,
        CancellationToken clientAbort,
        ResponsesEmulatorPlanContext? emulator = null)
    {
        PipeWriter output = response.BodyWriter;
        using var encoder = ResponsesClient.CreateStreamEncoder(
            output,
            bridgeContext,
            disclosure?.Model,
            timeProvider: null,
            emulator?.Decoration,
            emulator is null ? null : bytes => PersistEmulatorBytes(emulator, bytes));
        bool emitted = false;
        bool failed = await CopilotChatBridgeDecoder.DecodeSseAsync(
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

                encoder.Write(item);
            },
            _ => SseOutput.FlushAsync(output, deadlineAbort, clientAbort, token),
            token,
            effects.Add,
            flushFinal: () => SseOutput.FlushEndAsync(output, clientAbort),
            maxOutputChars: bridgeContext.OutputCharLimit,
            requestModel: bridgeContext.RequestModel);
        if (!emitted)
        {
            response.StatusCode = 200;
        }

        if (failed || deadlineAbort.Requested)
        {
            effects.Add("stream_upstream_failed");
        }

        return PatchTerminal.None;
    }

    private static async Task<PatchTerminal> WriteTranslatedChatStreamAsync(
        UpstreamExchange exchange,
        HttpResponse response,
        List<string> effects,
        OverloadFallbackModelDisclosure? disclosure,
        OpenAiChatResponseContext chatContext,
        bool fromResponses,
        SseOutput.DeadlineAbort deadlineAbort,
        CancellationToken token,
        CancellationToken clientAbort)
    {
        PipeWriter output = response.BodyWriter;
        var encoder = ChatClient.CreateStreamEncoder(output, chatContext, disclosure?.Model);
        bool emitted = false;
        Action<ConversationStreamEvent> emit = item =>
        {
            if (!emitted)
            {
                emitted = true;
                response.StatusCode = 200;
                response.ContentType = "text/event-stream";
                response.Headers.CacheControl = "no-cache";
            }

            encoder.Write(item);
        };
        bool failed = fromResponses
            ? await CopilotResponsesSseDecoder.DecodeAsync(
                ct => exchange.Response.Content.ReadAsStreamAsync(ct),
                emit,
                _ => SseOutput.FlushAsync(output, deadlineAbort, clientAbort, token),
                token,
                flushFinal: () => SseOutput.FlushEndAsync(output, clientAbort),
                client: ClientProtocol.OpenAiChat)
            : await CopilotMessagesSseDecoder.DecodeAsync(
                ct => exchange.Response.Content.ReadAsStreamAsync(ct),
                emit,
                _ => SseOutput.FlushAsync(output, deadlineAbort, clientAbort, token),
                token,
                flushFinal: () => SseOutput.FlushEndAsync(output, clientAbort));
        if (!emitted)
        {
            response.StatusCode = 200;
        }

        if (failed || deadlineAbort.Requested)
        {
            effects.Add("stream_upstream_failed");
        }

        return PatchTerminal.None;
    }

    private static async Task<PatchTerminal> WriteTranslatedMessagesResponsesStreamAsync(
        UpstreamExchange exchange,
        HttpResponse response,
        List<string> effects,
        OverloadFallbackModelDisclosure? disclosure,
        OpenAiResponsesBridgeContext bridgeContext,
        SseOutput.DeadlineAbort deadlineAbort,
        CancellationToken token,
        CancellationToken clientAbort,
        ResponsesEmulatorPlanContext? emulator = null)
    {
        PipeWriter output = response.BodyWriter;
        using var encoder = ResponsesClient.CreateStreamEncoder(
            output,
            bridgeContext,
            disclosure?.Model,
            timeProvider: null,
            emulator?.Decoration,
            emulator is null ? null : bytes => PersistEmulatorBytes(emulator, bytes));
        bool emitted = false;
        bool failed = await CopilotMessagesSseDecoder.DecodeAsync(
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

                encoder.Write(item);
            },
            _ => SseOutput.FlushAsync(output, deadlineAbort, clientAbort, token),
            token,
            flushFinal: () => SseOutput.FlushEndAsync(output, clientAbort));
        if (!emitted)
        {
            response.StatusCode = 200;
        }

        if (failed || deadlineAbort.Requested)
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
                    FlushResult flush = result.IsCompleted
                        // These are the frames of the upstream's clean end of stream: only the
                        // client may interrupt them, never a deadline that just expired.
                        ? await SseOutput.FlushEndAsync(writer, clientAbort)
                        : await SseOutput.FlushAsync(writer, deadlineAbort, clientAbort, token);
                    if (flush.IsCanceled)
                    {
                        // A canceled flush is the deadline or the client, never a clean end of
                        // stream: the throw lets the outer filter decide which one it was.
                        token.ThrowIfCancellationRequested();
                        return;
                    }

                    if (flush.IsCompleted)
                    {
                        if (deadlineAbort.Requested)
                        {
                            // The deadline aborted the final flush even though the writer reported
                            // a completed one: the response was truncated, not drained.
                            effects.Add("stream_upstream_failed");
                        }

                        // Otherwise the peer stopped reading: a peer-ended response is not an
                        // upstream failure, and a token that fires afterwards never reclassifies it.
                        return;
                    }
                }

                if (result.IsCompleted)
                {
                    // The final frame was read and flushed. A clean EOF never re-checks a token
                    // that fires afterwards; only a deadline that aborted the final flush truncated
                    // the stream even though the writer reported a non-canceled flush.
                    if (deadlineAbort.Requested)
                    {
                        effects.Add("stream_upstream_failed");
                    }

                    break;
                }
            }
        }
        finally
        {
            await reader.CompleteAsync();
        }
    }
}
