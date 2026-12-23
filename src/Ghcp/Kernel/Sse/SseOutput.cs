using System.IO.Pipelines;
using System.Runtime.CompilerServices;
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

    private static ValueTask<FlushResult> AwaitFlushAsync(
        ValueTask<FlushResult> flush,
        PipeWriter writer,
        DeadlineAbort deadlineAbort,
        CancellationToken clientAbort,
        CancellationToken upstreamToken)
    {
        ValueTaskAwaiter<FlushResult> awaiter = flush.GetAwaiter();
        if (awaiter.IsCompleted)
        {
            // A writer that finished the flush before the deadline's callback was armed can no
            // longer be retracted: no registration is created for a flush that is already there.
            return Completed(flush, deadlineAbort, clientAbort, upstreamToken);
        }

        var state = new PendingFlush(writer, deadlineAbort, awaiter, clientAbort, upstreamToken);
        state.Start();
        return new ValueTask<FlushResult>(state.Completion);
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

    /// <summary>
    /// Arbitrates one pending flush between the writer's own completion and the upstream deadline.
    /// The writer's completion is recorded before its result is read, so a deadline that fires at
    /// that instant still sees a delivered frame; the deadline callback may probe the source's
    /// status only while the source is still unconsumed.
    /// </summary>
    private sealed class PendingFlush(
        PipeWriter writer,
        DeadlineAbort deadlineAbort,
        ValueTaskAwaiter<FlushResult> awaiter,
        CancellationToken clientAbort,
        CancellationToken upstreamToken)
    {
        private readonly TaskCompletionSource<FlushResult> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly Lock _sync = new();

        private CancellationTokenRegistration _registration;
        private bool _consumed;

        public Task<FlushResult> Completion => _completion.Task;

        public void Start()
        {
            // The deadline registration is attached first: a flush that completes inline must not
            // leave a callback that could still fire against an already consumed source.
            _registration = upstreamToken.UnsafeRegister(static value => ((PendingFlush)value!).OnDeadline(), this);
            awaiter.UnsafeOnCompleted(OnFlushCompleted);
        }

        private void OnFlushCompleted()
        {
            lock (_sync)
            {
                // Recorded before GetResult consumes the pooled source: OnDeadline arbitrates on
                // this flag and must never probe a source whose result has been taken.
                _consumed = true;
            }

            _registration.Dispose();
            FlushResult result;
            try
            {
                result = awaiter.GetResult();
            }
            catch (OperationCanceledException error)
            {
                // A flush the deadline canceled is reported by the writer; the response ends.
                Abort();
                _completion.TrySetException(error);
                return;
            }
            catch (Exception error)
            {
                _completion.TrySetException(error);
                return;
            }

            if (result.IsCanceled)
            {
                Abort();
            }

            _completion.TrySetResult(result);
        }

        public void OnDeadline()
        {
            if (!DeadlineWon(clientAbort, upstreamToken))
            {
                return;
            }

            lock (_sync)
            {
                // The writer's own status decides: a flush it already published delivered its frame
                // even before this method's continuation runs, and one still pending is the stalled
                // response the deadline exists to end. The probe is legal only while unconsumed.
                if (_consumed || awaiter.IsCompleted)
                {
                    return;
                }
            }

            // Abort here rather than after the flush: a writer that ignores cancellation (Kestrel's
            // HTTP/1.1 output producer) otherwise keeps the request blocked past the deadline. The
            // abort completes the pending flush, and the caller records the stream's effects.
            deadlineAbort.AbortNow();
            writer.CancelPendingFlush();
        }

        /// <summary>Ends the response when the deadline, not the client, canceled this flush.</summary>
        private void Abort()
        {
            if (DeadlineWon(clientAbort, upstreamToken))
            {
                deadlineAbort.AbortNow();
            }
        }
    }
}
