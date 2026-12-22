using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamRecovery;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

public sealed class UpstreamRecoveryPolicyTests
{
    public static IEnumerable<int> StatusRows() => Rows("statuses");

    public static IEnumerable<int> BackoffRows() => Rows("backoff");

    public static IEnumerable<int> ConnectionRows() => Rows("connections");

    internal static JsonDocument ReadOracle() =>
        FixtureJson.ReadDocument(Path.Combine(FixtureJson.FixtureDirectory("UpstreamRecovery"), "policy.oracle.json"));

    internal static IEnumerable<int> Rows(string table)
    {
        using JsonDocument document = ReadOracle();
        return Enumerable.Range(0, document.RootElement.GetProperty(table).GetArrayLength());
    }

    [Test, MethodDataSource(nameof(StatusRows)), Timeout(10_000)]
    public async Task ReplaysOnlyAllowedStatusClasses(int index, CancellationToken ct)
    {
        using JsonDocument document = ReadOracle();
        JsonElement row = document.RootElement.GetProperty("statuses")[index];
        UpstreamRetryClass retryClass = row.GetProperty("retryClass").GetString() switch
        {
            "none" => UpstreamRetryClass.None,
            "capacity" => UpstreamRetryClass.Capacity,
            "effect-free" => UpstreamRetryClass.EffectFree,
            _ => throw new InvalidDataException("Unknown retry class in the recovery oracle."),
        };

        ct.ThrowIfCancellationRequested();
        await Assert.That(UpstreamAttempt.CanReplayStatus(retryClass, row.GetProperty("status").GetInt32()))
            .IsEqualTo(row.GetProperty("replay").GetBoolean());
    }

    [Test, MethodDataSource(nameof(BackoffRows)), Timeout(10_000)]
    public async Task FullJitterDelayMatchesReference(int index, CancellationToken ct)
    {
        using JsonDocument document = ReadOracle();
        JsonElement row = document.RootElement.GetProperty("backoff")[index];
        double random = row.GetProperty("random").GetDouble();
        var options = new UpstreamRecoveryOptions(
            baseDelay: TimeSpan.FromMilliseconds(row.GetProperty("baseDelayMs").GetInt32()),
            maxDelay: TimeSpan.FromMilliseconds(row.GetProperty("maxDelayMs").GetInt32()),
            jitter: () => random);
        long delay = UpstreamRecoveryPolicy.BackoffMilliseconds(
            options, row.GetProperty("retryCount").GetInt32(), row.GetProperty("remainingMs").GetInt32());

        ct.ThrowIfCancellationRequested();
        await Assert.That(delay).IsEqualTo(row.GetProperty("delayMs").GetInt64());
    }

    [Test, MethodDataSource(nameof(ConnectionRows)), Timeout(10_000)]
    public async Task RetriesOnlyMeasuredConnectionErrors(int index, CancellationToken ct)
    {
        using JsonDocument document = ReadOracle();
        JsonElement row = document.RootElement.GetProperty("connections")[index];
        Exception error = row.GetProperty("shape").GetString() switch
        {
            "refused" => Connection(SocketError.ConnectionRefused),
            "host-not-found" => Connection(SocketError.HostNotFound),
            "try-again" => Connection(SocketError.TryAgain),
            "reset" => Connection(SocketError.ConnectionReset),
            "timeout" => new TaskCanceledException("connect", new TimeoutException()),
            "tls" => new HttpRequestException(HttpRequestError.SecureConnectionError, "TLS", new AuthenticationException()),
            "proxy" => new HttpRequestException(HttpRequestError.ProxyTunnelError, "Tunnel"),
            "unknown" => new HttpRequestException("Unclassified"),
            "nested" => new HttpRequestException("Connect", new IOException("Endpoint", new SocketException((int)SocketError.HostNotFound))),
            "aggregate" => new HttpRequestException("Connect", new AggregateException(
                new InvalidOperationException(), new SocketException((int)SocketError.ConnectionRefused))),
            "aggregate-timeout" => new HttpRequestException("Connect", new AggregateException(
                new SocketException((int)SocketError.ConnectionRefused), new SocketException((int)SocketError.TimedOut))),
            "depth-5" => AtDepth(5),
            "depth-6" => AtDepth(6),
            _ => throw new InvalidDataException("Unknown connection shape in the recovery oracle."),
        };

        ct.ThrowIfCancellationRequested();
        await Assert.That(ConnectionEstablishmentClassifier.Classify(error)).IsEqualTo(row.GetProperty("classification").GetString());
    }

    [Test, Timeout(10_000)]
    public async Task LongUpstreamDeadlineDoesNotExpireAtTimerMaximum(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        TimeSpan maximumTimerDelay = TimeSpan.FromMilliseconds(uint.MaxValue - 1L);
        using var policy = new UpstreamTimeoutPolicy(clock, maximumTimerDelay + TimeSpan.FromSeconds(2), ct);

        clock.Advance(maximumTimerDelay);
        await Assert.That(policy.Token.IsCancellationRequested).IsFalse();
        clock.Advance(TimeSpan.FromMilliseconds(1999));
        await Assert.That(policy.Token.IsCancellationRequested).IsFalse();
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await Assert.That(policy.Token.IsCancellationRequested).IsTrue();
    }

    [Test, Arguments(false), Arguments(true), Timeout(10_000)]
    public async Task BodyCompletionReleasesTheSlotBeforeExchangeDisposal(bool stream, CancellationToken ct)
    {
        using var queue = new UpstreamAdmissionQueue(concurrency: 1);
        AdmissionLease first = await queue.AcquireAsync(new AdmissionRequest(), ct);
        using var exchange = new UpstreamExchange(
            new HttpResponseMessage { Content = new ByteArrayContent([42]) }, first, null, ct);
        Task<AdmissionLease> next = queue.AcquireAsync(new AdmissionRequest(), ct).AsTask();

        await Assert.That(next.IsCompleted).IsFalse();
        if (stream)
        {
            Stream body = await exchange.Response.Content.ReadAsStreamAsync(exchange.Token);
            byte[] buffer = new byte[1];
            await body.ReadExactlyAsync(buffer, exchange.Token);
            await Assert.That(await body.ReadAsync(Memory<byte>.Empty, exchange.Token)).IsEqualTo(0);
            await Assert.That(next.IsCompleted).IsFalse();
            await Assert.That(await body.ReadAsync(buffer, exchange.Token)).IsEqualTo(0);
        }
        else
        {
            _ = await exchange.Response.Content.ReadAsByteArrayAsync(exchange.Token);
        }

        using AdmissionLease granted = await next;
        exchange.Dispose();
        await Assert.That(queue.Snapshot().Active).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task CancellationTearsTheResponseDownBeforeReleasingTheSlot(CancellationToken ct)
    {
        using var queue = new UpstreamAdmissionQueue(concurrency: 1);
        using var cancellation = new CancellationTokenSource();
        AdmissionLease lease = await queue.AcquireAsync(new AdmissionRequest(), ct);
        Task<AdmissionLease>? next = null;
        var content = new ObservingContent(() => queue.Snapshot().Active, () => next?.IsCompleted ?? false);
        var exchange = new UpstreamExchange(
            new HttpResponseMessage { Content = content }, lease, null, cancellation.Token);
        try
        {
            next = queue.AcquireAsync(new AdmissionRequest(), ct).AsTask();
            await Assert.That(next.IsCompleted).IsFalse();

            cancellation.Cancel();

            // The abort disposes the upstream response first: the slot is still held and the
            // queued request has not been granted yet, so it can never start on a draining
            // connection.
            await Assert.That(content.Disposed).IsTrue();
            await Assert.That(content.ActiveAtDispose).IsEqualTo(1);
            await Assert.That(content.NextGrantedAtDispose).IsFalse();

            using AdmissionLease granted = await next.WaitAsync(ct);
            await Assert.That(queue.Snapshot().Active).IsEqualTo(1);
        }
        finally
        {
            exchange.Dispose();
        }
    }

    [Test, Timeout(10_000)]
    public async Task AThrowingTeardownStillReleasesTheSlotAndNeverEscapesTheDeadlineCallback(CancellationToken ct)
    {
        using var queue = new UpstreamAdmissionQueue(concurrency: 1);
        using var cancellation = new CancellationTokenSource();
        AdmissionLease lease = await queue.AcquireAsync(new AdmissionRequest(), ct);
        var content = new ThrowingDisposeContent();
        var exchange = new UpstreamExchange(
            new HttpResponseMessage { Content = content }, lease, null, cancellation.Token);
        try
        {
            Task<AdmissionLease> next = queue.AcquireAsync(new AdmissionRequest(), ct).AsTask();
            await Assert.That(next.IsCompleted).IsFalse();

            // A content whose disposal throws must neither fail the cancellation callback that
            // runs the teardown nor keep the admission slot while the connection is already gone.
            cancellation.Cancel();

            await Assert.That(content.Disposed).IsTrue();
            using AdmissionLease granted = await next.WaitAsync(ct);
            await Assert.That(queue.Snapshot().Active).IsEqualTo(1);
        }
        finally
        {
            exchange.Dispose();
        }
    }

    [Test, Timeout(10_000)]
    public async Task FailedBodyReadKeepsTheSlotUntilTheExchangeIsDisposed(CancellationToken ct)
    {
        using var queue = new UpstreamAdmissionQueue(concurrency: 1);
        AdmissionLease lease = await queue.AcquireAsync(new AdmissionRequest(), ct);
        var exchange = new UpstreamExchange(
            new HttpResponseMessage { Content = new FaultingReadContent() }, lease, null, ct);
        try
        {
            Task<AdmissionLease> next = queue.AcquireAsync(new AdmissionRequest(), ct).AsTask();
            await Assert.That(next.IsCompleted).IsFalse();

            Stream body = await exchange.Response.Content.ReadAsStreamAsync(exchange.Token);
            await Assert.ThrowsAsync<IOException>(() => body.ReadAsync(new byte[1], exchange.Token).AsTask());

            // A failed copy is not a completed body: the slot returns only after teardown.
            await Assert.That(next.IsCompleted).IsFalse();
            await Assert.That(queue.Snapshot().Active).IsEqualTo(1);

            exchange.Dispose();
            using AdmissionLease granted = await next.WaitAsync(ct);
        }
        finally
        {
            exchange.Dispose();
        }
    }

    private sealed class ObservingContent(Func<int> activeSlots, Func<bool>? nextGranted = null) : HttpContent
    {
        public bool Disposed { get; private set; }

        public int ActiveAtDispose { get; private set; } = -1;

        public bool NextGrantedAtDispose { get; private set; }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Task.CompletedTask;

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            ActiveAtDispose = activeSlots();
            NextGrantedAtDispose = nextGranted?.Invoke() ?? false;
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class ThrowingDisposeContent : HttpContent
    {
        public bool Disposed { get; private set; }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Task.CompletedTask;

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
            throw new InvalidOperationException("the aborted connection could not be torn down cleanly");
        }
    }

    private sealed class FaultingReadContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Task.FromException(new IOException("failed body read"));

        protected override Stream CreateContentReadStream(CancellationToken cancellationToken) => new FailedBodyStream();

        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) =>
            Task.FromResult<Stream>(new FailedBodyStream());

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return true;
        }

        private sealed class FailedBodyStream : Stream
        {
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

            public override int Read(byte[] buffer, int offset, int count) =>
                throw new IOException("failed body read");

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
                ValueTask.FromException<int>(new IOException("failed body read"));

            public override void Flush()
            {
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }

    private static HttpRequestException Connection(SocketError code) => new("Connect", new SocketException((int)code));

    private static Exception AtDepth(int depth)
    {
        Exception error = new SocketException((int)SocketError.ConnectionRefused);
        for (int i = 0; i < depth; i++)
        {
            error = new IOException("Nested transport", error);
        }

        return error;
    }
}
