using System.IO.Pipelines;
using Microsoft.AspNetCore.Http;

namespace Ghcp.Kernel.Sse;

internal static class SseOutput
{
    internal static ValueTask<FlushResult> FlushAsync(
        PipeWriter writer, DeadlineAbort deadlineAbort, CancellationToken clientAbort, CancellationToken upstreamToken)
    {
        // The upstream token is the union of the client abort and the upstream deadline, so a
        // pending flush observes both. A flush that already completed needs no supervision.
        ValueTask<FlushResult> flush = writer.FlushAsync(upstreamToken);
        return flush.IsCompleted || !upstreamToken.CanBeCanceled
            ? flush
            : AwaitFlushAsync(flush, writer, deadlineAbort, clientAbort, upstreamToken);
    }

    private static async ValueTask<FlushResult> AwaitFlushAsync(
        ValueTask<FlushResult> flush,
        PipeWriter writer,
        DeadlineAbort deadlineAbort,
        CancellationToken clientAbort,
        CancellationToken upstreamToken)
    {
        var state = new PendingFlush(writer, flush, deadlineAbort, clientAbort, upstreamToken);
        using CancellationTokenRegistration registration =
            upstreamToken.UnsafeRegister(static value => ((PendingFlush)value!).OnDeadline(), state);
        try
        {
            FlushResult result = await flush;
            // A flush the deadline interrupted is reported by the writer or was still pending when
            // the deadline observed it; the response already aborted at that point. A flush that
            // completed before the deadline means the peer drained in time: it keeps a clean EOF.
            if (result.IsCanceled && DeadlineWon(clientAbort, upstreamToken))
            {
                deadlineAbort.Request();
            }

            return result;
        }
        catch (OperationCanceledException) when (DeadlineWon(clientAbort, upstreamToken))
        {
            deadlineAbort.Request();
            throw;
        }
    }

    private static bool DeadlineWon(CancellationToken clientAbort, CancellationToken upstreamToken) =>
        upstreamToken.IsCancellationRequested && !clientAbort.IsCancellationRequested;

    internal sealed class DeadlineAbort(HttpResponse response)
    {
        private int _requested;

        public bool Requested => Volatile.Read(ref _requested) != 0;

        public void Request() => Volatile.Write(ref _requested, 1);

        public void AbortIfRequested()
        {
            if (Requested)
            {
                response.HttpContext.Abort();
            }
        }

        /// <summary>Aborts immediately from the deadline path so a flush no writer cancels unwinds.</summary>
        public void AbortNow()
        {
            Request();
            response.HttpContext.Abort();
        }
    }

    private sealed class PendingFlush(
        PipeWriter writer,
        ValueTask<FlushResult> flush,
        DeadlineAbort deadlineAbort,
        CancellationToken clientAbort,
        CancellationToken upstreamToken)
    {
        public void OnDeadline()
        {
            // A flush that already completed before the deadline drained in time and must not be
            // disturbed; one still pending is the stalled response the deadline exists to end.
            if (flush.IsCompleted || !DeadlineWon(clientAbort, upstreamToken))
            {
                return;
            }

            // Abort here rather than after the flush: a writer that ignores cancellation (Kestrel's
            // HTTP/1.1 output producer) otherwise keeps the request blocked past the deadline. The
            // abort completes the pending flush, and the caller records the stream's effects.
            deadlineAbort.AbortNow();
            writer.CancelPendingFlush();
        }
    }
}
