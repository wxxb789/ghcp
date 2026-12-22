using System.IO.Pipelines;
using Microsoft.AspNetCore.Http;

namespace Ghcp.Kernel.Sse;

internal static class SseOutput
{
    internal static ValueTask<FlushResult> FlushAsync(
        PipeWriter writer, DeadlineAbort deadlineAbort, CancellationToken clientAbort, CancellationToken upstreamToken)
    {
        ValueTask<FlushResult> flush = writer.FlushAsync(clientAbort);
        return flush.IsCompleted || !upstreamToken.CanBeCanceled || upstreamToken == clientAbort
            ? flush
            : AwaitPendingFlushAsync(flush, writer, deadlineAbort, clientAbort, upstreamToken);
    }

    private static async ValueTask<FlushResult> AwaitPendingFlushAsync(
        ValueTask<FlushResult> flush,
        PipeWriter writer,
        DeadlineAbort deadlineAbort,
        CancellationToken clientAbort,
        CancellationToken upstreamToken)
    {
        // A deadline that interrupts a pending flush means the peer is not draining: cancel the
        // pending flush so the pipeline unwinds, and mark the response for a server-side abort so
        // a stalled client cannot retain Kestrel's buffered response after the deadline. The
        // caller aborts once the stream's effects are recorded; a flush that completed (or only
        // races a client abort) leaves the response free to finish with EOF.
        var state = new PendingFlush(writer, flush);
        using CancellationTokenRegistration registration =
            upstreamToken.UnsafeRegister(static value => ((PendingFlush)value!).OnDeadline(), state);
        FlushResult result = await flush;
        if (state.DeadlineFired && !clientAbort.IsCancellationRequested)
        {
            deadlineAbort.Request();
        }

        return result;
    }

    internal sealed class DeadlineAbort(HttpResponse response)
    {
        private bool _requested;

        public void Request() => _requested = true;

        public void AbortIfRequested()
        {
            if (_requested)
            {
                response.HttpContext.Abort();
            }
        }
    }

    private sealed class PendingFlush(PipeWriter writer, ValueTask<FlushResult> flush)
    {
        public bool DeadlineFired;

        public void OnDeadline()
        {
            if (flush.IsCompleted)
            {
                return;
            }

            DeadlineFired = true;
            writer.CancelPendingFlush();
        }
    }
}
