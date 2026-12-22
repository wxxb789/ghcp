using System.IO.Pipelines;

namespace Ghcp.Kernel.Sse;

internal static class SseOutput
{
    internal static ValueTask<FlushResult> FlushAsync(
        PipeWriter writer, CancellationToken clientAbort, CancellationToken upstreamToken)
    {
        ValueTask<FlushResult> flush = writer.FlushAsync(clientAbort);
        return flush.IsCompleted || !upstreamToken.CanBeCanceled || upstreamToken == clientAbort
            ? flush
            : AwaitPendingFlushAsync(flush, writer, upstreamToken);
    }

    private static async ValueTask<FlushResult> AwaitPendingFlushAsync(
        ValueTask<FlushResult> flush, PipeWriter writer, CancellationToken upstreamToken)
    {
        // Kestrel aborts the response if a pending flush's token is canceled. A deadline only
        // interrupts the pending flush, leaving Kestrel free to finish the response and deliver
        // a clean EOF when the peer drains. A peer that never drains wedged transport buffers
        // releases the request pipeline at the deadline, but Kestrel can retain the connection
        // until the transport resets or times out; no server-side abort is forced here because
        // that would discard bytes already handed to Kestrel for a draining client.
        using CancellationTokenRegistration registration =
            upstreamToken.UnsafeRegister(static state => ((PipeWriter)state!).CancelPendingFlush(), writer);
        return await flush;
    }
}
