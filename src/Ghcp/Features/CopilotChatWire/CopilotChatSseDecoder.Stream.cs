using System.Buffers;
using System.IO.Pipelines;
using System.Net.Sockets;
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
        Action<string>? addEffect = null,
        Func<ValueTask<FlushResult>>? flushFinal = null)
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
                    // A completed read already holds the upstream's genuine end of stream, so the
                    // frames it delivered are decoded whatever the deadline token now says: a
                    // deadline arriving at that exact instant never drops the final finish frame.
                    bool final = result.IsCompleted;
                    while ((final || !cancellationToken.IsCancellationRequested)
                        && frames.TryRead(ref reader, out SseFrame frame, final))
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
                    // A completed read is the upstream's genuine end of stream. Completing it after a
                    // declared finish reason or a decoded [DONE] loses no content, while a deadline
                    // that canceled this stream before either truncated it: completing there would
                    // emit a synthetic normal message_stop for the cut, so the cancellation stands.
                    if (cancellationToken.IsCancellationRequested && !decoder.CleanTerminal && !decoder.HasStopReason)
                    {
                        throw new OperationCanceledException(cancellationToken);
                    }

                    decoder.Complete(emitEvent);
                }

                if (wrote)
                {
                    // A clean terminal frame completes the translated response: the upstream is done,
                    // so only the client may interrupt it, never a deadline that just expired. An
                    // error frame for a malformed chunk is terminal too while the upstream is still
                    // open, so it keeps the deadline-supervised flush.
                    FlushResult flushed = decoder.CleanTerminal && flushFinal is not null
                        ? await flushFinal()
                        : await flush(cancellationToken);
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
            catch (Exception exception) when (IsTeardown(exception))
            {
                // Teardown of an aborted upstream never replaces the terminal classification.
            }
            finally
            {
                try
                {
                    await upstream.DisposeAsync();
                }
                catch (Exception exception) when (IsTeardown(exception))
                {
                    // A detached upstream still released its admission slot.
                }
            }
        }
    }

    private static bool IsTeardown(Exception exception) =>
        exception is OperationCanceledException or IOException or SocketException or ObjectDisposedException;

    private static async Task<bool> WriteReadFailureAsync(
        CopilotChatSseDecoder decoder,
        Exception exception,
        Action<ConversationStreamEvent> emit,
        Func<CancellationToken, ValueTask<FlushResult>> flush,
        CancellationToken cancellationToken)
    {
        // A teardown failure under a canceled token is the deadline or the client, never a clean
        // end of stream: the throw lets the caller's filter tell the two apart and record the
        // upstream failure when the deadline won.
        cancellationToken.ThrowIfCancellationRequested();

        ProxyError error = ProxyErrorMapping.IsTimeoutLike(exception)
            ? new ProxyError(ProxyErrorKind.Timeout, 504, ProxyErrorMapping.TimeoutMessage)
            : ProxyError.Internal(ProxyErrorMapping.InternalMessage);
        decoder.Fail(error, emit);
        FlushResult flushed = await flush(cancellationToken);
        return !flushed.IsCanceled && !flushed.IsCompleted;
    }
}
