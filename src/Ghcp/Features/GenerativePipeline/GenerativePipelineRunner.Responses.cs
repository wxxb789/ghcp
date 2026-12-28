using System.Buffers;
using System.IO.Pipelines;
using System.Text.Json.Nodes;
using Ghcp.Features.CopilotResponsesWire;
using Ghcp.Kernel.Sse;
using Ghcp.Kernel.Wire;

namespace Ghcp.Features.GenerativePipeline;

public sealed partial class GenerativePipelineRunner
{
    private static async Task<PatchTerminal> WriteResponsesStreamAsync(
        Stream upstream,
        HttpResponse response,
        List<string> effects,
        OverloadFallbackModelDisclosure? disclosure,
        SseOutput.DeadlineAbort deadlineAbort,
        CancellationToken token,
        CancellationToken clientAbort,
        ResponsesEmulatorPlanContext? emulator = null)
    {
        PipeReader reader = PipeReader.Create(upstream, UpstreamReaderOptions);
        PipeWriter writer = response.BodyWriter;
        using var frameReader = new SseFrameReader(SseFieldRule.FetchEventStream);
        bool persisted = false;
        Action<JsonObject>? onTerminal = emulator is null
            ? null
            : terminalResponse =>
            {
                if (persisted)
                {
                    return;
                }

                persisted = true;
                PersistEmulatorJson(emulator, terminalResponse);
            };
        var pipeline = new ResponsesStreamFramePipeline(emulator?.Decoration, onTerminal);
        Func<ReadOnlyMemory<byte>, ReadOnlyMemory<byte>>? rewriteData = disclosure is null ? null : disclosure.RewriteData;
        bool headersStarted = false;
        bool downstreamEnded = false;
        bool upstreamFailed = false;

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
                    // A server-side deadline abort also cancels RequestAborted, so the flag decides.
                    upstreamFailed = !clientAbort.IsCancellationRequested || deadlineAbort.Requested;
                    break;
                }

                if (result.IsCanceled || clientAbort.IsCancellationRequested)
                {
                    reader.AdvanceTo(result.Buffer.Start, result.Buffer.End);
                    upstreamFailed = !clientAbort.IsCancellationRequested || deadlineAbort.Requested;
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

                        pipeline.WriteFrame(writer, in frame, rewriteData);
                        wroteFrame = true;
                    }

                    consumedPosition = sequenceReader.Position;
                }

                reader.AdvanceTo(consumedPosition, buffer.End);

                if (wroteFrame)
                {
                    try
                    {
                        FlushResult flush = result.IsCompleted
                            // These are the frames of the upstream's clean end of stream: only the
                            // client may interrupt them, never a deadline that just expired.
                            ? await SseOutput.FlushEndAsync(writer, clientAbort)
                            : await SseOutput.FlushAsync(writer, deadlineAbort, clientAbort, token);
                        if (flush.IsCanceled || flush.IsCompleted)
                        {
                            downstreamEnded = true;
                            // Only a flush the deadline aborted truncated the stream; its cancellation
                            // wins even when it also canceled RequestAborted. A flush the peer ended
                            // stays clean, and a clean EOF never re-checks a token that fires later.
                            upstreamFailed = flush.IsCanceled
                                ? SseOutput.DeadlineWon(deadlineAbort, token, clientAbort)
                                : deadlineAbort.Requested;
                            break;
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        downstreamEnded = !SseOutput.DeadlineWon(deadlineAbort, token, clientAbort);
                        upstreamFailed = !downstreamEnded;
                        break;
                    }
                }

                if (clientAbort.IsCancellationRequested && !deadlineAbort.Requested)
                {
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
            await reader.CompleteAsync();
        }

        if (!headersStarted)
        {
            response.StatusCode = 200;
        }

        // A deadline that aborted any flush truncated the response, even when the writer reported a
        // non-canceled result for it.
        upstreamFailed |= deadlineAbort.Requested;
        if (upstreamFailed)
        {
            effects.Add("stream_upstream_failed");
        }

        return pipeline.Complete(downstreamEnded || clientAbort.IsCancellationRequested, upstreamFailed);
    }
}
