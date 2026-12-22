using System.IO.Pipelines;
using Ghcp.Kernel.Sse;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Ghcp.CodecTests;

public sealed class SseOutputTests
{
    [Test, Timeout(10_000)]
    public async Task FlushThatCompletedBeforeTheDeadlineIsNeverAborted(CancellationToken ct)
    {
        Scenario scenario = Scenario.Create();
        ValueTask<FlushResult> flush = SseOutput.FlushAsync(
            scenario.Writer, scenario.DeadlineAbort, scenario.ClientAbort.Token, scenario.UpstreamToken.Token);
        await scenario.Writer.Started.WaitAsync(ct);
        await Assert.That(scenario.Writer.FlushToken).IsEqualTo(scenario.UpstreamToken.Token);

        // The peer drained the response while the deadline was being reported: a flush that
        // completed in time must keep a clean EOF instead of resetting the connection.
        scenario.Writer.Complete(new FlushResult(isCanceled: false, isCompleted: false));
        FlushResult result = await flush;
        scenario.UpstreamToken.Cancel();
        scenario.DeadlineAbort.AbortIfRequested();

        await Assert.That(result.IsCanceled).IsFalse();
        await Assert.That(scenario.Aborted).IsFalse();
        await Assert.That(scenario.Writer.CancelRequests).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task DeadlineAbortsAFlushThatIsStillPending(CancellationToken ct)
    {
        Scenario scenario = Scenario.Create();
        ValueTask<FlushResult> flush = SseOutput.FlushAsync(
            scenario.Writer, scenario.DeadlineAbort, scenario.ClientAbort.Token, scenario.UpstreamToken.Token);
        await scenario.Writer.Started.WaitAsync(ct);

        scenario.UpstreamToken.Cancel();
        await scenario.Writer.CancelRequested.WaitAsync(ct);

        // The writer may ignore the cancellation and finish the write afterwards; the response
        // was already ended by the deadline.
        await Assert.That(scenario.Aborted).IsTrue();
        scenario.Writer.Complete(new FlushResult(isCanceled: false, isCompleted: false));
        FlushResult result = await flush;
        await Assert.That(result.IsCanceled).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DeadlineCanceledFlushExceptionAbortsTheResponse(CancellationToken ct)
    {
        Scenario scenario = Scenario.Create();
        ValueTask<FlushResult> flush = SseOutput.FlushAsync(
            scenario.Writer, scenario.DeadlineAbort, scenario.ClientAbort.Token, scenario.UpstreamToken.Token);
        await scenario.Writer.Started.WaitAsync(ct);

        scenario.UpstreamToken.Cancel();
        await scenario.Writer.CancelRequested.WaitAsync(ct);
        scenario.Writer.CompleteException(new OperationCanceledException(scenario.UpstreamToken.Token));

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await flush);
        scenario.DeadlineAbort.AbortIfRequested();
        await Assert.That(scenario.Aborted).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task ClientAbortOutranksTheDeadlineAndNeverRequestsServerSideAbort(CancellationToken ct)
    {
        Scenario scenario = Scenario.Create();
        scenario.ClientAbort.Cancel();
        scenario.UpstreamToken.Cancel();
        ValueTask<FlushResult> flush = SseOutput.FlushAsync(
            scenario.Writer, scenario.DeadlineAbort, scenario.ClientAbort.Token, scenario.UpstreamToken.Token);
        await scenario.Writer.Started.WaitAsync(ct);
        scenario.Writer.Complete(new FlushResult(isCanceled: true, isCompleted: false));

        await Assert.That((await flush).IsCanceled).IsTrue();
        scenario.DeadlineAbort.AbortIfRequested();
        await Assert.That(scenario.Aborted).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FlushCompletedBeforeTheDeadlineCancellationIsNeverAborted(CancellationToken ct)
    {
        Scenario scenario = Scenario.Create();
        ValueTask<FlushResult> flush = SseOutput.FlushAsync(
            scenario.Writer, scenario.DeadlineAbort, scenario.ClientAbort.Token, scenario.UpstreamToken.Token);
        await scenario.Writer.Started.WaitAsync(ct);

        // The peer drained, and only then did the deadline fire: the deadline must not reset a
        // response that already completed its flush.
        scenario.Writer.Complete(new FlushResult(isCanceled: false, isCompleted: false));
        scenario.UpstreamToken.Cancel();

        await Assert.That((await flush).IsCanceled).IsFalse();
        scenario.DeadlineAbort.AbortIfRequested();
        await Assert.That(scenario.Aborted).IsFalse();
        await Assert.That(scenario.Writer.CancelRequests).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task SynchronouslyCanceledFlushUnderTheDeadlineAbortsTheResponse(CancellationToken ct)
    {
        Scenario scenario = Scenario.Create(canceledFlush: true);
        scenario.UpstreamToken.Cancel();

        ValueTask<FlushResult> flush = SseOutput.FlushAsync(
            scenario.Writer, scenario.DeadlineAbort, scenario.ClientAbort.Token, scenario.UpstreamToken.Token);
        await scenario.Writer.Started.WaitAsync(ct);

        // The writer reported the deadline cancellation inline; the response still ends and the
        // outcome is recorded as a server-side abort.
        await Assert.That((await flush).IsCanceled).IsTrue();
        await Assert.That(scenario.DeadlineAbort.Requested).IsTrue();
        await Assert.That(scenario.Aborted).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task DeadlineAbortStaysReportedEvenWhenAbortCancelsTheClientToken(CancellationToken ct)
    {
        Scenario scenario = Scenario.Create();
        // Kestrel aborts the request context too, so RequestAborted fires from the server abort.
        scenario.Lifetime.OnAbort = scenario.ClientAbort.Cancel;
        ValueTask<FlushResult> flush = SseOutput.FlushAsync(
            scenario.Writer, scenario.DeadlineAbort, scenario.ClientAbort.Token, scenario.UpstreamToken.Token);
        await scenario.Writer.Started.WaitAsync(ct);

        scenario.UpstreamToken.Cancel();
        await scenario.Writer.CancelRequested.WaitAsync(ct);
        scenario.Writer.Complete(new FlushResult(isCanceled: false, isCompleted: false));
        await flush;

        await Assert.That(scenario.ClientAbort.IsCancellationRequested).IsTrue();
        await Assert.That(scenario.DeadlineAbort.Requested).IsTrue();
    }

    private sealed class Scenario : IDisposable
    {
        private Scenario(bool canceledFlush)
        {
            Context = new DefaultHttpContext();
            Lifetime = new AbortLifetime();
            Context.Features.Set<IHttpRequestLifetimeFeature>(Lifetime);
            Writer = new GatedWriter(canceledFlush);
            DeadlineAbort = new SseOutput.DeadlineAbort(Context.Response);
        }

        public DefaultHttpContext Context { get; }

        public AbortLifetime Lifetime { get; }

        public GatedWriter Writer { get; }

        public SseOutput.DeadlineAbort DeadlineAbort { get; }

        public CancellationTokenSource ClientAbort { get; } = new();

        public CancellationTokenSource UpstreamToken { get; } = new();

        public bool Aborted => Lifetime.Aborted;

        public static Scenario Create(bool canceledFlush = false) => new(canceledFlush);

        public void Dispose()
        {
            ClientAbort.Dispose();
            UpstreamToken.Dispose();
        }
    }

    private sealed class AbortLifetime : IHttpRequestLifetimeFeature
    {
        public CancellationToken RequestAborted { get; set; }

        public bool Aborted { get; private set; }

        internal Action? OnAbort { get; set; }

        public void Abort()
        {
            Aborted = true;
            OnAbort?.Invoke();
        }
    }

    private sealed class GatedWriter(bool canceledFlush = false) : PipeWriter
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _cancelRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<FlushResult> _flush = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Started => _started.Task;

        public Task CancelRequested => _cancelRequested.Task;

        public CancellationToken FlushToken { get; private set; }

        public int CancelRequests { get; private set; }

        public void Complete(FlushResult result) => _flush.TrySetResult(result);

        public void CompleteException(Exception error) => _flush.TrySetException(error);

        public override void Advance(int bytes)
        {
        }

        public override Memory<byte> GetMemory(int sizeHint = 0) => new byte[Math.Max(sizeHint, 1)];

        public override Span<byte> GetSpan(int sizeHint = 0) => new byte[Math.Max(sizeHint, 1)];

        public override void CancelPendingFlush()
        {
            CancelRequests++;
            _cancelRequested.TrySetResult();
        }

        public override void Complete(Exception? exception = null)
        {
        }

        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default)
        {
            FlushToken = cancellationToken;
            _started.TrySetResult();
            return canceledFlush
                ? new ValueTask<FlushResult>(new FlushResult(isCanceled: true, isCompleted: false))
                : new ValueTask<FlushResult>(_flush.Task);
        }
    }
}
