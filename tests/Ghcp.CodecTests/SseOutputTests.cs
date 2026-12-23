using System.IO.Pipelines;
using System.Threading.Tasks.Sources;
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
        await scenario.Gate.Started.WaitAsync(ct);
        await Assert.That(scenario.Gate.FlushToken).IsEqualTo(scenario.UpstreamToken.Token);

        // The peer drained the response while the deadline was being reported: a flush that
        // completed in time must keep a clean EOF instead of resetting the connection.
        scenario.Gate.Complete(new FlushResult(isCanceled: false, isCompleted: false));
        FlushResult result = await flush;
        scenario.UpstreamToken.Cancel();
        scenario.DeadlineAbort.AbortIfRequested();

        await Assert.That(result.IsCanceled).IsFalse();
        await Assert.That(scenario.Aborted).IsFalse();
        await Assert.That(scenario.Gate.CancelRequests).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task DeadlineAbortsAFlushThatIsStillPending(CancellationToken ct)
    {
        Scenario scenario = Scenario.Create();
        ValueTask<FlushResult> flush = SseOutput.FlushAsync(
            scenario.Writer, scenario.DeadlineAbort, scenario.ClientAbort.Token, scenario.UpstreamToken.Token);
        await scenario.Gate.Started.WaitAsync(ct);

        scenario.UpstreamToken.Cancel();
        await scenario.Gate.CancelRequested.WaitAsync(ct);

        // The writer may ignore the cancellation and finish the write afterwards; the response
        // was already ended by the deadline.
        await Assert.That(scenario.Aborted).IsTrue();
        scenario.Gate.Complete(new FlushResult(isCanceled: false, isCompleted: false));
        FlushResult result = await flush;
        await Assert.That(result.IsCanceled).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DeadlineCanceledFlushExceptionAbortsTheResponse(CancellationToken ct)
    {
        Scenario scenario = Scenario.Create();
        ValueTask<FlushResult> flush = SseOutput.FlushAsync(
            scenario.Writer, scenario.DeadlineAbort, scenario.ClientAbort.Token, scenario.UpstreamToken.Token);
        await scenario.Gate.Started.WaitAsync(ct);

        scenario.UpstreamToken.Cancel();
        await scenario.Gate.CancelRequested.WaitAsync(ct);
        scenario.Gate.CompleteException(new OperationCanceledException(scenario.UpstreamToken.Token));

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
        await scenario.Gate.Started.WaitAsync(ct);
        scenario.Gate.Complete(new FlushResult(isCanceled: true, isCompleted: false));

        await Assert.That((await flush).IsCanceled).IsTrue();
        scenario.DeadlineAbort.AbortIfRequested();
        await Assert.That(scenario.Aborted).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FlushThatCompletedBeforeTheDeadlineIsNeverAbortedBeforeItsContinuationRuns(CancellationToken ct)
    {
        var source = new ControlledFlushSource();
        Scenario scenario = Scenario.CreateWith(new ControlledFlushWriter(source));
        ValueTask<FlushResult> flush = SseOutput.FlushAsync(
            scenario.Writer, scenario.DeadlineAbort, scenario.ClientAbort.Token, scenario.UpstreamToken.Token);

        // The writer published the result while the source still defers its continuation: the
        // deadline fires between Complete and Resume, before the awaiting method could observe it.
        source.Complete(new FlushResult(isCanceled: false, isCompleted: false));
        scenario.UpstreamToken.Cancel();

        // A delivered frame belongs to the response: a deadline that fires afterwards never
        // retracts it, whatever the thread pool happens to do with the continuation.
        await Assert.That(scenario.DeadlineAbort.Requested).IsFalse();
        await Assert.That(scenario.Aborted).IsFalse();
        await Assert.That(((ControlledFlushWriter)scenario.Writer).CancelRequests).IsEqualTo(0);

        source.Resume();
        await Assert.That((await flush).IsCanceled).IsFalse();
        await Assert.That(scenario.DeadlineAbort.Requested).IsFalse();
        await Assert.That(scenario.Aborted).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task SynchronouslyCanceledFlushUnderTheDeadlineAbortsTheResponse(CancellationToken ct)
    {
        Scenario scenario = Scenario.Create(canceledFlush: true);
        scenario.UpstreamToken.Cancel();

        ValueTask<FlushResult> flush = SseOutput.FlushAsync(
            scenario.Writer, scenario.DeadlineAbort, scenario.ClientAbort.Token, scenario.UpstreamToken.Token);
        await scenario.Gate.Started.WaitAsync(ct);

        // The writer reported the deadline cancellation inline; the response still ends and the
        // outcome is recorded as a server-side abort.
        await Assert.That((await flush).IsCanceled).IsTrue();
        await Assert.That(scenario.DeadlineAbort.Requested).IsTrue();
        await Assert.That(scenario.Aborted).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task SynchronouslyThrownDeadlineCancellationAbortsTheResponse(CancellationToken ct)
    {
        Scenario scenario = Scenario.CreateWith(new ThrowingWriter());
        scenario.UpstreamToken.Cancel();

        // Kestrel's HTTP/1.1 writer rejects an already-canceled token by throwing instead of
        // returning a canceled flush; the deadline still owns the end of the response.
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await SseOutput.FlushAsync(
            scenario.Writer, scenario.DeadlineAbort, scenario.ClientAbort.Token, scenario.UpstreamToken.Token));

        await Assert.That(scenario.DeadlineAbort.Requested).IsTrue();
        await Assert.That(scenario.Aborted).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task SynchronouslyThrownFlushUnderAClientAbortNeverRequestsServerSideAbort(CancellationToken ct)
    {
        Scenario scenario = Scenario.CreateWith(new ThrowingWriter());
        scenario.ClientAbort.Cancel();
        scenario.UpstreamToken.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await SseOutput.FlushAsync(
            scenario.Writer, scenario.DeadlineAbort, scenario.ClientAbort.Token, scenario.UpstreamToken.Token));

        await Assert.That(scenario.DeadlineAbort.Requested).IsFalse();
        await Assert.That(scenario.Aborted).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task DeadlineNeverTouchesAConsumedFlushSource(CancellationToken ct)
    {
        var source = new VersionedFlushSource();
        Scenario scenario = Scenario.CreateWith(new VersionedFlushWriter(source));
        // Cancel inside the window this test exists for: the source has handed over its result and
        // its owner already reset it. A deadline callback that inspected the ValueTask would throw
        // out of Cancel right here; SseOutput records the consumption before it reads the result and
        // drops the registration first, so the callback never runs against the reset source.
        source.AfterConsumed = scenario.UpstreamToken.Cancel;
        ValueTask<FlushResult> flush = SseOutput.FlushAsync(
            scenario.Writer, scenario.DeadlineAbort, scenario.ClientAbort.Token, scenario.UpstreamToken.Token);
        source.Complete(new FlushResult(isCanceled: false, isCompleted: false));

        await Assert.That((await flush).IsCanceled).IsFalse();
        // The writer's result was already published, so the deadline neither ends the response nor
        // touches the source it can no longer inspect.
        await Assert.That(scenario.DeadlineAbort.Requested).IsFalse();
        await Assert.That(scenario.Aborted).IsFalse();
        await Assert.That(((VersionedFlushWriter)scenario.Writer).CancelRequests).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task DeadlineAbortStaysReportedEvenWhenAbortCancelsTheClientToken(CancellationToken ct)
    {
        Scenario scenario = Scenario.Create();
        // Kestrel aborts the request context too, so RequestAborted fires from the server abort.
        scenario.Lifetime.OnAbort = scenario.ClientAbort.Cancel;
        ValueTask<FlushResult> flush = SseOutput.FlushAsync(
            scenario.Writer, scenario.DeadlineAbort, scenario.ClientAbort.Token, scenario.UpstreamToken.Token);
        await scenario.Gate.Started.WaitAsync(ct);

        scenario.UpstreamToken.Cancel();
        await scenario.Gate.CancelRequested.WaitAsync(ct);
        scenario.Gate.Complete(new FlushResult(isCanceled: false, isCompleted: false));
        await flush;

        await Assert.That(scenario.ClientAbort.IsCancellationRequested).IsTrue();
        await Assert.That(scenario.DeadlineAbort.Requested).IsTrue();
    }

    private sealed class Scenario
    {
        private Scenario(PipeWriter writer)
        {
            Context = new DefaultHttpContext();
            Lifetime = new AbortLifetime();
            Context.Features.Set<IHttpRequestLifetimeFeature>(Lifetime);
            Writer = writer;
            DeadlineAbort = new SseOutput.DeadlineAbort(Context.Response);
        }

        public DefaultHttpContext Context { get; }

        public AbortLifetime Lifetime { get; }

        public PipeWriter Writer { get; }

        public GatedWriter Gate => (GatedWriter)Writer;

        public SseOutput.DeadlineAbort DeadlineAbort { get; }

        public CancellationTokenSource ClientAbort { get; } = new();

        public CancellationTokenSource UpstreamToken { get; } = new();

        public bool Aborted => Lifetime.Aborted;

        public static Scenario Create(bool canceledFlush = false) => new(new GatedWriter(canceledFlush));

        public static Scenario CreateWith(PipeWriter writer) => new(writer);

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

    private sealed class ThrowingWriter : PipeWriter
    {
        public override void Advance(int bytes)
        {
        }

        public override Memory<byte> GetMemory(int sizeHint = 0) => new byte[Math.Max(sizeHint, 1)];

        public override Span<byte> GetSpan(int sizeHint = 0) => new byte[Math.Max(sizeHint, 1)];

        public override void CancelPendingFlush()
        {
        }

        public override void Complete(Exception? exception = null)
        {
        }

        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default) =>
            throw new OperationCanceledException(cancellationToken);
    }

    private sealed class VersionedFlushWriter(VersionedFlushSource source) : PipeWriter
    {
        public int CancelRequests { get; private set; }

        public override void Advance(int bytes)
        {
        }

        public override Memory<byte> GetMemory(int sizeHint = 0) => new byte[Math.Max(sizeHint, 1)];

        public override Span<byte> GetSpan(int sizeHint = 0) => new byte[Math.Max(sizeHint, 1)];

        public override void CancelPendingFlush() => CancelRequests++;

        public override void Complete(Exception? exception = null)
        {
        }

        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default) =>
            source.AsValueTask();
    }

    private sealed class ControlledFlushWriter(ControlledFlushSource source) : PipeWriter
    {
        public int CancelRequests { get; private set; }

        public override void Advance(int bytes)
        {
        }

        public override Memory<byte> GetMemory(int sizeHint = 0) => new byte[Math.Max(sizeHint, 1)];

        public override Span<byte> GetSpan(int sizeHint = 0) => new byte[Math.Max(sizeHint, 1)];

        public override void CancelPendingFlush() => CancelRequests++;

        public override void Complete(Exception? exception = null)
        {
        }

        public override ValueTask<FlushResult> FlushAsync(CancellationToken cancellationToken = default) =>
            source.AsValueTask();
    }

    /// <summary>A flush source whose continuation the test releases explicitly.</summary>
    private sealed class ControlledFlushSource : IValueTaskSource<FlushResult>
    {
        private readonly Lock _sync = new();
        private FlushResult _result;
        private Action<object?>? _continuation;
        private object? _state;
        private bool _completed;

        public ValueTask<FlushResult> AsValueTask() => new(this, 0);

        public void Complete(FlushResult result)
        {
            lock (_sync)
            {
                _result = result;
                _completed = true;
            }
        }

        /// <summary>Resumes the awaiting caller: no continuation runs before this call.</summary>
        public void Resume()
        {
            Action<object?>? continuation;
            object? state;
            lock (_sync)
            {
                continuation = _continuation;
                state = _state;
            }

            continuation?.Invoke(state);
        }

        public FlushResult GetResult(short token)
        {
            lock (_sync)
            {
                return _result;
            }
        }

        public ValueTaskSourceStatus GetStatus(short token)
        {
            lock (_sync)
            {
                return _completed ? ValueTaskSourceStatus.Succeeded : ValueTaskSourceStatus.Pending;
            }
        }

        public void OnCompleted(
            Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
        {
            lock (_sync)
            {
                _continuation = continuation;
                _state = state;
            }
        }
    }

    /// <summary>A pooled flush source that rejects any use of a token it already handed out.</summary>
    private sealed class VersionedFlushSource : IValueTaskSource<FlushResult>
    {
        private readonly TaskCompletionSource<FlushResult> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _version = 1;

        /// <summary>Runs in the window where the source is already reset but the registration is live.</summary>
        internal Action? AfterConsumed { get; set; }

        public ValueTask<FlushResult> AsValueTask() => new(this, (short)_version);

        internal void Complete(FlushResult result) => _completion.TrySetResult(result);

        public FlushResult GetResult(short token)
        {
            Check(token);
            try
            {
                return _completion.Task.GetAwaiter().GetResult();
            }
            finally
            {
                // The owner may now reset this source for the next flush.
                _version++;
                AfterConsumed?.Invoke();
            }
        }

        public ValueTaskSourceStatus GetStatus(short token)
        {
            Check(token);
            return _completion.Task.IsCompletedSuccessfully
                ? ValueTaskSourceStatus.Succeeded
                : ValueTaskSourceStatus.Pending;
        }

        public void OnCompleted(
            Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
        {
            Check(token);
            _completion.Task.ContinueWith(
                static (_, pair) =>
                {
                    var (action, captured) = ((Action<object?>, object?))pair!;
                    action(captured);
                },
                (continuation, state),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        private void Check(short token)
        {
            if (token != _version)
            {
                throw new InvalidOperationException("the flush source was already consumed and reset");
            }
        }
    }
}
