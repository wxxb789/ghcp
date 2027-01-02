using System.Buffers;
using System.IO.Pipelines;
using System.Net.Sockets;
using System.Text.Json;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.JsonRewrite;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Sse;

namespace Ghcp.Features.CopilotChatWire;

public static partial class CopilotChatBridgeDecoder
{
    public static bool DecodeSse(
        ReadOnlyMemory<byte> upstreamSse,
        Action<ConversationStreamEvent> emit,
        Action<string>? addEffect = null,
        int maxOutputChars = DefaultMaxOutputChars,
        string? requestModel = null,
        TimeProvider? timeProvider = null)
    {
        JsonParseObserver.IrDecode();
        var reader = new BridgeSseState(emit, addEffect, maxOutputChars, requestModel, timeProvider);
        using var frames = new SseFrameReader(SseFieldRule.FetchEventStream);
        var sequence = new SequenceReader<byte>(new ReadOnlySequence<byte>(upstreamSse));
        while (!reader.Terminal && frames.TryRead(ref sequence, out SseFrame frame, isFinalBlock: true))
        {
            if (!reader.DecodeFrame(frame.Data))
            {
                break;
            }
        }

        reader.Complete();
        return reader.Failed;
    }

    public static async Task<bool> DecodeSseAsync(
        Func<CancellationToken, Task<Stream>> openStream,
        Action<ConversationStreamEvent> emit,
        Func<CancellationToken, ValueTask<FlushResult>> flush,
        CancellationToken cancellationToken,
        Action<string>? addEffect = null,
        Func<ValueTask<FlushResult>>? flushFinal = null,
        int maxOutputChars = DefaultMaxOutputChars,
        string? requestModel = null,
        TimeProvider? timeProvider = null)
    {
        JsonParseObserver.IrDecode();
        var reader = new BridgeSseState(emit, addEffect, maxOutputChars, requestModel, timeProvider);
        Stream upstream;
        try
        {
            upstream = await openStream(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            reader.Fail("Upstream Chat Completions stream failed.", "upstream_chat_error");
            FlushResult flushed = await flush(cancellationToken);
            return !flushed.IsCanceled && !flushed.IsCompleted;
        }

        PipeReader pipe = PipeReader.Create(upstream, new StreamPipeReaderOptions(leaveOpen: true));
        using var frames = new SseFrameReader(SseFieldRule.FetchEventStream);
        bool wrote = false;
        Action<ConversationStreamEvent> emitEvent = item =>
        {
            emit(item);
            wrote = true;
        };

        try
        {
            while (true)
            {
                ReadResult result;
                try
                {
                    result = await pipe.ReadAsync(cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    reader.Fail("Upstream Chat Completions stream failed.", "upstream_chat_error");
                    break;
                }

                if (result.IsCanceled)
                {
                    pipe.AdvanceTo(result.Buffer.Start);
                    throw new OperationCanceledException(cancellationToken);
                }

                {
                    var sequence = new SequenceReader<byte>(result.Buffer);
                    bool final = result.IsCompleted;
                    while (!reader.Terminal && (final || !cancellationToken.IsCancellationRequested)
                        && frames.TryRead(ref sequence, out SseFrame frame, final))
                    {
                        if (!reader.DecodeFrame(frame.Data))
                        {
                            break;
                        }
                    }

                    pipe.AdvanceTo(sequence.Position, result.Buffer.End);
                }

                if (result.IsCompleted && !reader.Terminal)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    reader.Complete();
                }

                if (wrote)
                {
                    FlushResult flushed = reader.CleanTerminal && flushFinal is not null
                        ? await flushFinal()
                        : await flush(cancellationToken);
                    if (flushed.IsCanceled || flushed.IsCompleted)
                    {
                        return false;
                    }

                    wrote = false;
                }

                if (reader.Terminal)
                {
                    return reader.Failed;
                }
            }
        }
        finally
        {
            try
            {
                await pipe.CompleteAsync();
            }
            catch (Exception exception) when (IsTeardown(exception))
            {
            }
            finally
            {
                try
                {
                    await upstream.DisposeAsync();
                }
                catch (Exception exception) when (IsTeardown(exception))
                {
                }
            }
        }

        if (wrote)
        {
            FlushResult flushed = await flush(cancellationToken);
            if (flushed.IsCanceled || flushed.IsCompleted)
            {
                return false;
            }
        }

        return reader.Failed;
    }

    private static bool IsTeardown(Exception exception) =>
        exception is OperationCanceledException or IOException or SocketException or ObjectDisposedException;

    private sealed class BridgeSseState
    {
        private readonly Action<ConversationStreamEvent> _emit;
        private readonly BridgeState _state;

        public BridgeSseState(
            Action<ConversationStreamEvent> emit,
            Action<string>? addEffect,
            int maxOutputChars,
            string? requestModel,
            TimeProvider? timeProvider)
        {
            _emit = emit;
            _state = new BridgeState(addEffect, maxOutputChars, emit, emitStreamEvents: true, timeProvider)
            {
                Model = requestModel ?? string.Empty,
            };
        }

        public bool Terminal { get; private set; }

        public bool Failed { get; private set; }

        public bool CleanTerminal { get; private set; }

        public void Fail(string message, string kind)
        {
            if (Terminal)
            {
                return;
            }

            _state.EmitResponseStarted();
            _emit(new ConversationStreamEvent.StreamFailedEvent(new ProxyError(
                ProxyErrorKind.TranslationFailure,
                502,
                message,
                Code: kind)));
            Terminal = true;
            Failed = true;
            CleanTerminal = true;
        }

        public bool DecodeFrame(ReadOnlyMemory<byte> data)
        {
            if (Terminal || data.IsEmpty)
            {
                return !Terminal;
            }

            if (data.Span.SequenceEqual("[DONE]"u8))
            {
                Complete();
                return false;
            }

            ReadOnlyMemory<byte> payload = CopilotChatResponseFields.EnsureValidUtf8(data);
            JsonRewriteParseResult parsed;
            try
            {
                parsed = JsonRewriteParser.Parse(payload, rejectDuplicateKeys: false);
            }
            catch (JsonException)
            {
                Fail("Upstream Chat Completions stream failed.", "upstream_chat_error");
                return false;
            }

            if (!parsed.Success)
            {
                Fail("Upstream Chat Completions stream failed.", "upstream_chat_error");
                return false;
            }

            try
            {
                _state.HandleChunk(parsed.Root!);
                return true;
            }
            catch (ProxyErrorException exception)
            {
                _state.EmitResponseStarted();
                _emit(new ConversationStreamEvent.StreamFailedEvent(exception.Error));
                Terminal = true;
                Failed = true;
                CleanTerminal = true;
                return false;
            }
        }

        public void Complete()
        {
            if (Terminal)
            {
                return;
            }

            if (_state.FinishReason is null)
            {
                Fail("Upstream Chat Completions stream ended before a finish reason was observed.", "upstream_stream_eof");
                return;
            }

            (ConversationStopReason stop, string? errorMessage, string? errorKind) =
                BridgeState.MapFinish(_state.FinishReason);
            if (errorKind is not null)
            {
                Fail(errorMessage!, errorKind);
                return;
            }

            foreach (BridgeLane lane in _state.UnopenedLanes)
            {
                _emit(new ConversationStreamEvent.PartStartedEvent(
                    lane.Key,
                    ConversationStreamPartKind.ToolCall,
                    lane.UpstreamId is null ? null : ConversationText.FromOwned(lane.UpstreamId),
                    lane.Name is null ? null : ConversationText.FromOwned(lane.Name)));
            }

            _emit(new ConversationStreamEvent.ResponseCompletedEvent(stop, _state.Usage));
            Terminal = true;
            CleanTerminal = true;
        }
    }
}
