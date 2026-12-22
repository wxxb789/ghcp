using System.Buffers;
using System.IO.Pipelines;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Sse;

namespace Ghcp.Features.CopilotChatWire;

public sealed partial class CopilotChatSseDecoder
{
    /// <summary>Runs translated Chat SSE; returns true for a terminal error flushed to an open downstream.</summary>
    public static async Task<bool> DecodeAsync(
        Func<CancellationToken, Task<Stream>> openStream,
        Action<ConversationStreamEvent> emit,
        Func<CancellationToken, ValueTask<FlushResult>> flush,
        CancellationToken cancellationToken,
        Action<string>? addEffect = null)
    {
        var decoder = new CopilotChatSseDecoder(addEffect);
        Stream upstream;
        try
        {
            upstream = await openStream(cancellationToken);
        }
        catch (Exception exception)
        {
            return await WriteReadFailureAsync(decoder, exception, emit, flush, cancellationToken);
        }

        PipeReader pipe = PipeReader.Create(upstream, new StreamPipeReaderOptions(leaveOpen: true));
        using var frames = new SseFrameReader(SseFieldRule.FetchEventStream);
        bool wrote = false;
        bool failed = false;
        Action<ConversationStreamEvent> emitEvent = item =>
        {
            emit(item);
            wrote = true;
            failed |= item.Kind == ConversationStreamEventKind.StreamFailed;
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
                    // The deadline or the client canceled the wait for the next frame. Only the
                    // caller can tell which one it was, so never report it as a clean end of stream.
                    throw;
                }
                catch (Exception exception)
                {
                    return await WriteReadFailureAsync(decoder, exception, emit, flush, cancellationToken);
                }

                if (result.IsCanceled)
                {
                    pipe.AdvanceTo(result.Buffer.Start);
                    throw new OperationCanceledException(cancellationToken);
                }

                {
                    var reader = new SequenceReader<byte>(result.Buffer);
                    while (!cancellationToken.IsCancellationRequested && frames.TryRead(ref reader, out SseFrame frame, result.IsCompleted))
                    {
                        if (!decoder.DecodeFrame(frame.Data, emitEvent))
                        {
                            break;
                        }
                    }

                    pipe.AdvanceTo(reader.Position, result.Buffer.End);
                }

                if (result.IsCompleted)
                {
                    decoder.Complete(emitEvent);
                }

                if (wrote)
                {
                    FlushResult flushed = await flush(cancellationToken);
                    if (flushed.IsCanceled || flushed.IsCompleted)
                    {
                        return false;
                    }

                    wrote = false;
                }

                if (decoder._terminal)
                {
                    return failed;
                }
            }
        }
        finally
        {
            try
            {
                await pipe.CompleteAsync();
            }
            finally
            {
                await upstream.DisposeAsync();
            }
        }
    }

    private static async Task<bool> WriteReadFailureAsync(
        CopilotChatSseDecoder decoder,
        Exception exception,
        Action<ConversationStreamEvent> emit,
        Func<CancellationToken, ValueTask<FlushResult>> flush,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        ProxyError error = ProxyErrorMapping.IsTimeoutLike(exception)
            ? new ProxyError(ProxyErrorKind.Timeout, 504, ProxyErrorMapping.TimeoutMessage)
            : ProxyError.Internal(ProxyErrorMapping.InternalMessage);
        decoder.Fail(error, emit);
        FlushResult flushed = await flush(cancellationToken);
        return !flushed.IsCanceled && !flushed.IsCompleted;
    }
}
