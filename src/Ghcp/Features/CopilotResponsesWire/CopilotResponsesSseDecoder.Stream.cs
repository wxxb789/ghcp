using System.Buffers;
using System.IO.Pipelines;
using System.Net.Sockets;
using Ghcp.Kernel.Conversation;
using Ghcp.Kernel.ProxyErrors;
using Ghcp.Kernel.Sse;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.CopilotResponsesWire;

public sealed partial class CopilotResponsesSseDecoder
{
    /// <summary>Runs translated Responses SSE; true for a delivered failure frame.</summary>
    public static async Task<bool> DecodeAsync(
        Func<CancellationToken, Task<Stream>> openStream,
        Action<ConversationStreamEvent> emit,
        Func<CancellationToken, ValueTask<FlushResult>> flush,
        CancellationToken cancellationToken,
        Func<ValueTask<FlushResult>>? flushFinal = null,
        ClientProtocol client = ClientProtocol.AnthropicMessages,
        Action<PatchTerminal>? observeTerminal = null)
    {
        var decoder = new CopilotResponsesSseDecoder(client);
        bool Return(bool value)
        {
            observeTerminal?.Invoke(decoder.Terminal);
            return value;
        }
        Stream upstream;
        try
        {
            upstream = await openStream(cancellationToken);
        }
        catch (Exception exception)
        {
            return Return(await WriteReadFailureAsync(exception, emit, flush, cancellationToken));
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
                    // The deadline or the client canceled the wait for the next frame; only the caller
                    // can tell which, so never report it as a clean end of stream.
                    throw;
                }
                catch (Exception exception)
                {
                    return Return(await WriteReadFailureAsync(exception, emit, flush, cancellationToken));
                }

                if (result.IsCanceled)
                {
                    pipe.AdvanceTo(result.Buffer.Start);
                    throw new OperationCanceledException(cancellationToken);
                }

                {
                    var reader = new SequenceReader<byte>(result.Buffer);
                    // A completed read already holds the upstream's genuine end of stream, so its frames
                    // are decoded whatever the deadline token now says.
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

                if (wrote)
                {
                    FlushResult flushed = decoder.CleanTerminal && flushFinal is not null
                        ? await flushFinal()
                        : await flush(cancellationToken);
                    if (flushed.IsCanceled || flushed.IsCompleted)
                    {
                        return Return(false);
                    }

                    wrote = false;
                }

                if (decoder._terminal)
                {
                    return Return(failed);
                }

                if (result.IsCompleted)
                {
                    // A completed read is the upstream's genuine end of stream. A terminal event already
                    // completed the message; otherwise the protocol's own rule frames one failure.
                    if (cancellationToken.IsCancellationRequested && !decoder.CleanTerminal)
                    {
                        throw new OperationCanceledException(cancellationToken);
                    }

                    decoder.Complete(emitEvent);
                    if (wrote)
                    {
                        FlushResult flushed = await (flushFinal is not null
                            ? flushFinal()
                            : flush(cancellationToken));
                        if (flushed.IsCanceled || flushed.IsCompleted)
                        {
                            return Return(false);
                        }
                    }

                    return Return(failed);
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
