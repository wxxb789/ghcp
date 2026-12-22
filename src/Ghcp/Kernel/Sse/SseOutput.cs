using System.IO.Pipelines;
using Microsoft.AspNetCore.Http;

namespace Ghcp.Kernel.Sse;

internal static class SseOutput
{
    internal static ValueTask<FlushResult> FlushAsync(
        PipeWriter writer, DeadlineAbort deadlineAbort, CancellationToken clientAbort, CancellationToken upstreamToken)
    {
        ValueTask<FlushResult> flush;
        try
        {
            // The upstream token is the union of the client abort and the upstream deadline, so a
            // pending flush observes both. A flush without a live deadline cannot be aborted.
            flush = writer.FlushAsync(upstreamToken);
        }
        catch (OperationCanceledException) when (DeadlineWon(clientAbort, upstreamToken))
        {
            // A writer may reject an already-canceled token inline instead of returning a canceled
            // flush; the deadline still owns the end of the response.
            deadlineAbort.AbortNow();
            throw;
        }

        if (!upstreamToken.CanBeCanceled)
        {
            return flush;
        }

        return flush.IsCompleted
            ? Completed(flush, deadlineAbort, clientAbort, upstreamToken)
            : AwaitFlushAsync(flush, writer, deadlineAbort, clientAbort, upstreamToken);
    }

    /// <summary>
    /// Flushes the frames that carried the upstream's clean end of stream. The upstream response is
    /// already complete, so only the client may interrupt this flush: a deadline that expired while
    /// the end of stream was being confirmed must not truncate a frame the upstream delivered.
    /// </summary>
    internal static ValueTask<FlushResult> FlushEndAsync(PipeWriter writer, CancellationToken clientAbort) =>
        writer.FlushAsync(clientAbort);

    private static ValueTask<FlushResult> Completed(
        ValueTask<FlushResult> flush,
        DeadlineAbort deadlineAbort,
        CancellationToken clientAbort,
        CancellationToken upstreamToken)
    {
        // A writer that reports the deadline's cancellation inline never reaches the supervised
        // path, so arbitrate here: only a flush the deadline canceled ends the response.
        try
        {
            FlushResult result = flush.GetAwaiter().GetResult();
            if (result.IsCanceled && DeadlineWon(clientAbort, upstreamToken))
            {
                deadlineAbort.AbortNow();
            }

            return new ValueTask<FlushResult>(result);
        }
        catch (OperationCanceledException) when (DeadlineWon(clientAbort, upstreamToken))
        {
            deadlineAbort.AbortNow();
            throw;
        }
    }

    private static async ValueTask<FlushResult> AwaitFlushAsync(
        ValueTask<FlushResult> flush,
        PipeWriter writer,
        DeadlineAbort deadlineAbort,
        CancellationToken clientAbort,
        CancellationToken upstreamToken)
    {
        // A Task can be inspected any number of times, unlike the flush's ValueTask whose pooled
        // source is reset once it is consumed: the deadline callback must never touch that source.
        // The task also records the writer's completion before this method's continuation runs, so
        // a frame the writer drained is never invalidated by a deadline that fired at that moment.
        // Only a flush that did not complete inline pays for that: a Task-backed ValueTask reuses
        // its task, and a pooled source costs one task while the flush is pending.
        Task<FlushResult> completion = flush.AsTask();
        var state = new PendingFlush(writer, deadlineAbort, completion, clientAbort, upstreamToken);
        using CancellationTokenRegistration registration =
            upstreamToken.UnsafeRegister(static value => ((PendingFlush)value!).OnDeadline(), state);
        try
        {
            FlushResult result = await completion;
            if (result.IsCanceled)
            {
                // A flush the deadline interrupted is reported by the writer; the response ends.
                state.Abort();
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            state.Abort();
            throw;
        }
    }

    private static bool DeadlineWon(CancellationToken clientAbort, CancellationToken upstreamToken) =>
        upstreamToken.IsCancellationRequested && !clientAbort.IsCancellationRequested;

    /// <summary>
    /// Uniform terminal precedence: only the deadline ends a response as an upstream failure. A
    /// deadline abort also cancels RequestAborted, so the client flag alone never decides, and a
    /// clean end of stream keeps its verdict when the token fires afterwards.
    /// </summary>
    internal static bool DeadlineWon(DeadlineAbort deadlineAbort, CancellationToken upstreamToken, CancellationToken clientAbort) =>
        deadlineAbort.Requested || DeadlineWon(clientAbort, upstreamToken);

    internal sealed class DeadlineAbort(HttpResponse response)
    {
        private int _requested;

        /// <summary>True when the deadline, not the client, ended the response server-side.</summary>
        public bool Requested => Volatile.Read(ref _requested) != 0;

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
            Volatile.Write(ref _requested, 1);
            response.HttpContext.Abort();
        }
    }

    private sealed class PendingFlush(
        PipeWriter writer,
        DeadlineAbort deadlineAbort,
        Task<FlushResult> completion,
        CancellationToken clientAbort,
        CancellationToken upstreamToken)
    {
        public void OnDeadline()
        {
            // The task carries the writer's own completion flag, so a flush that drained before the
            // deadline delivered its frame and must not be disturbed; one still pending is the
            // stalled response the deadline exists to end.
            if (!DeadlineWon(clientAbort, upstreamToken) || completion.IsCompletedSuccessfully)
            {
                return;
            }

            // Abort here rather than after the flush: a writer that ignores cancellation (Kestrel's
            // HTTP/1.1 output producer) otherwise keeps the request blocked past the deadline. The
            // abort completes the pending flush, and the caller records the stream's effects.
            deadlineAbort.AbortNow();
            writer.CancelPendingFlush();
        }

        /// <summary>Ends the response when the deadline, not the client, canceled this flush.</summary>
        public void Abort()
        {
            if (DeadlineWon(clientAbort, upstreamToken))
            {
                deadlineAbort.AbortNow();
            }
        }
    }
}
