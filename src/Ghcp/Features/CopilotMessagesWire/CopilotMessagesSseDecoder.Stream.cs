using System.Buffers;
using System.IO.Pipelines;
using System.Net.Sockets;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Sse;

namespace Ghcp.Features.CopilotMessagesWire;

public sealed partial class CopilotMessagesSseDecoder
{
    /// <summary>Runs translated Messages SSE; true for a delivered failure frame.</summary>
    public static async Task<bool> DecodeAsync(
        Func<CancellationToken, Task<Stream>> openStream,
        Action<ConversationStreamEvent> emit,
        Func<CancellationToken, ValueTask<FlushResult>> flush,
        CancellationToken cancellationToken,
        Func<ValueTask<FlushResult>>? flushFinal = null)
    {
        var decoder = new CopilotMessagesSseDecoder();
        Stream upstream;
        try
        {
            upstream = await openStream(cancellationToken);
        }
        catch (Exception exception)
        {
            return await WriteReadFailureAsync(exception, emit, flush, cancellationToken);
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
                    throw;
                }
                catch (Exception exception)
                {
                    return await WriteReadFailureAsync(exception, emit, flush, cancellationToken);
                }

                if (result.IsCanceled)
                {
                    pipe.AdvanceTo(result.Buffer.Start);
                    throw new OperationCanceledException(cancellationToken);
                }

                {
                    var reader = new SequenceReader<byte>(result.Buffer);
                    bool final = result.IsCompleted;
                    while ((final || !cancellationToken.IsCancellationRequested)
                        && frames.TryRead(ref reader, out SseFrame frame, final))
                    {
                        if (!decoder.DecodeFrame(frame.Event, frame.Data, emitEvent))
                        {
                            break;
                        }
                    }

                    pipe.AdvanceTo(reader.Position, result.Buffer.End);
                }

                if (result.IsCompleted && !decoder._terminal)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    decoder.Complete(emitEvent);
                }

                if (wrote)
                {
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
        Exception exception,
        Action<ConversationStreamEvent> emit,
        Func<CancellationToken, ValueTask<FlushResult>> flush,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        ProxyError error = ProxyErrorMapping.IsTimeoutLike(exception)
            ? new ProxyError(ProxyErrorKind.Timeout, 504, ProxyErrorMapping.TimeoutMessage)
            : ProxyError.Internal(ProxyErrorMapping.InternalMessage);
        emit(new ConversationStreamEvent.StreamFailedEvent(error));
        FlushResult flushed = await flush(cancellationToken);
        return !flushed.IsCanceled && !flushed.IsCompleted;
    }
}
