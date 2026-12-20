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
