using System.Net;
using System.Text;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.ModelCatalog;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Features.UpstreamRecovery;
using Microsoft.Extensions.Time.Testing;
using ModelCatalogCache = Ghcp.Features.ModelCatalog.ModelCatalog;

namespace Ghcp.CodecTests;

public sealed class ModelCatalogTests
{
    private const string CatalogJson =
        """{"data":[{"id":"claude-opus-5.5","vendor":"Anthropic","name":"Claude Opus 5.5"},{"id":"claude-sonnet-5","name":"Claude Sonnet 5"},{"id":"claude-sonnet-4.5","vendor":null,"name":"Claude Sonnet 4.5"}]}""";

    [Test, Timeout(10_000)]
    public async Task ColdCacheLoadsOnceAndCarriesTheModelsApiVersion(CancellationToken ct)
    {
        var handler = new CatalogHttpHandler((_, _) => Json(CatalogJson));
        var bearer = new CatalogBearerSource();
        ModelCatalogCache catalog = CreateCatalog(handler, bearer);

        IReadOnlyList<CopilotModel> models = await catalog.GetModelsAsync(ct);

        await Assert.That(models.Count).IsEqualTo(3);
        await Assert.That(handler.Calls).IsEqualTo(1);
        await Assert.That(handler.ApiVersions[0]).IsEqualTo("2026-08-01");
        await Assert.That(bearer.Refreshes).IsEqualTo(0);
        await Assert.That(catalog.IsLoaded).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task APublishInsideTheClaimWindowStartsNoSecondFetch(CancellationToken ct)
    {
        var handler = new CatalogHttpHandler((_, _) => Json(CatalogJson));
        ModelCatalogCache catalog = CreateCatalog(handler);
        using var arrived = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int hookCalls = 0;
        catalog.BeforeClaim = () =>
        {
            if (Interlocked.Increment(ref hookCalls) == 1)
            {
                arrived.Set();
                release.Wait(ct);
            }
        };

        Task<IReadOnlyList<CopilotModel>> parked = Task.Run(() => catalog.GetModelsAsync(ct), ct);
        await Assert.That(arrived.Wait(TimeSpan.FromSeconds(5), ct)).IsTrue();

        await catalog.InitializeAsync(ct);
        release.Set();
        await parked.WaitAsync(TimeSpan.FromSeconds(5), TimeProvider.System, ct);

        await Assert.That(handler.Calls).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task TenConcurrentColdRequestsMakeOneUpstreamFetch(CancellationToken ct)
    {
        var handler = new CatalogHttpHandler((_, _) => Json(CatalogJson));
        var bearer = new CatalogBearerSource();
        ModelCatalogCache catalog = CreateCatalog(handler, bearer);

        Task[] requests = [.. Enumerable.Range(0, 10).Select(_ => catalog.GetModelsAsync(ct))];
        await Task.WhenAll(requests);

        await Assert.That(handler.Calls).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task FailingUpstreamMakesTenSequentialFetchesAndEveryCallerGetsAnError(CancellationToken ct)
    {
        var handler = new CatalogHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent("boom", Encoding.UTF8, "text/plain"),
        });
        var bearer = new CatalogBearerSource();
        ModelCatalogCache catalog = CreateCatalog(handler, bearer, new UpstreamRecoveryOptions(maxRetries: 0));

        Task[] requests = [.. Enumerable.Range(0, 10).Select(_ => catalog.GetModelsAsync(ct))];
        int failures = 0;
        foreach (Task request in requests)
        {
            try
            {
                await request;
            }
            catch (UpstreamFailureException)
            {
                failures++;
            }
        }

        await Assert.That(failures).IsEqualTo(10);
        await Assert.That(handler.Calls).IsEqualTo(10);
        await Assert.That(handler.MaxActive).IsEqualTo(1);
        await Assert.That(catalog.IsLoaded).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task TransientCatalogFailureIsRetriedByDefault(CancellationToken ct)
    {
        int calls = 0;
        var clock = new CatalogBackoffClock();
        var handler = new CatalogHttpHandler((_, _) => ++calls == 1
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : Json(CatalogJson));
        ModelCatalogCache catalog = CreateCatalog(
            handler, recovery: new UpstreamRecoveryOptions(jitter: static () => 0.5), timeProvider: clock);

        Task<IReadOnlyList<CopilotModel>> pending = catalog.GetModelsAsync(ct);
        await clock.BackoffRegistered.Task.WaitAsync(ct);
        clock.Advance(TimeSpan.FromSeconds(1));
        IReadOnlyList<CopilotModel> models = await pending.WaitAsync(ct);

        await Assert.That(models[0].Id.GetString()).IsEqualTo("claude-opus-5.5");
        await Assert.That(handler.Calls).IsEqualTo(2);
    }

    [Test, Timeout(10_000)]
    public async Task DeadlineExpiringWhileTheIndexIsBuiltIsNeverPublished(CancellationToken ct)
    {
        var clock = new FakeTimeProvider();
        var handler = new CatalogHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new DeadlineExpiringContent(Encoding.UTF8.GetBytes(CatalogJson), clock),
        });
        ModelCatalogCache catalog = CreateCatalog(
            handler, timeProvider: clock, upstreamTimeout: TimeSpan.FromSeconds(3));

        await Assert.ThrowsAsync<OperationCanceledException>(() => catalog.GetModelsAsync(ct));

        // The bytes arrived in time, but the deadline expired before the index was published.
        await Assert.That(catalog.IsLoaded).IsFalse();
        await Assert.That(handler.Calls).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task RateLimitStatusAndRetryAfterAreCarriedOver(CancellationToken ct)
    {
        var handler = new CatalogHttpHandler((_, _) =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)429)
            {
                Content = new StringContent(
                    """{"error":{"message":"slow down","type":"rate_limit_error"}}""",
                    Encoding.UTF8,
                    "application/json"),
            };
            response.Headers.TryAddWithoutValidation("retry-after", "7");
            return response;
        });
        ModelCatalogCache catalog = CreateCatalog(handler, recovery: new UpstreamRecoveryOptions(maxRetries: 0));

        UpstreamFailureException? failure = null;
        try
        {
            await catalog.GetModelsAsync(ct);
        }
        catch (UpstreamFailureException ex)
        {
            failure = ex;
        }

        await Assert.That(failure).IsNotNull();
        await Assert.That(failure!.StatusCode).IsEqualTo(429);
        await Assert.That(failure.RetryAfter).IsEqualTo("7");
        await Assert.That(failure.Body.Contains("rate_limit_error", StringComparison.Ordinal)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task UnauthorizedThenOkReplaysExactlyOnceWithTheRefreshedToken(CancellationToken ct)
    {
        var handler = new CatalogHttpHandler((_, call) =>
            call == 1
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : Json(CatalogJson));
        var bearer = new CatalogBearerSource();
        ModelCatalogCache catalog = CreateCatalog(handler, bearer);

        await catalog.InitializeAsync(ct);

        await Assert.That(handler.Calls).IsEqualTo(2);
        await Assert.That(handler.Authorizations[1]).IsEqualTo("Bearer refreshed-token");
        await Assert.That(bearer.Refreshes).IsEqualTo(1);
    }

    [Test, Timeout(10_000)]
    public async Task UnindexableBodyFailsTheLazyPathAndStartup(CancellationToken ct)
    {
        var handler = new CatalogHttpHandler((_, _) => Json("""{"data":"nope"}"""));
        ModelCatalogCache lazy = CreateCatalog(handler);
        ModelCatalogException? lazyError = null;
        try
        {
            await lazy.GetModelsAsync(ct);
        }
        catch (ModelCatalogException ex)
        {
            lazyError = ex;
        }

        await Assert.That(lazyError).IsNotNull();
        await Assert.That(lazyError!.Message.Contains("data", StringComparison.Ordinal)).IsTrue();

        var startupHandler = new CatalogHttpHandler((_, _) => Json("""{"data":[{"vendor":"v"}]}"""));
        ModelCatalogCache startup = CreateCatalog(startupHandler);
        ModelCatalogException? startupError = null;
        try
        {
            await startup.InitializeAsync(ct);
        }
        catch (ModelCatalogException ex)
        {
            startupError = ex;
        }

        await Assert.That(startupError).IsNotNull();
        await Assert.That(startupError!.Message.Contains("string id", StringComparison.Ordinal)).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task ANullCatalogEntryFailsTheLazyPathAndStartup(CancellationToken ct)
    {
        var handler = new CatalogHttpHandler((_, _) => Json("""{"data":[null]}"""));
        ModelCatalogCache lazy = CreateCatalog(handler);
        ModelCatalogException? lazyError = null;
        try
        {
            await lazy.GetModelsAsync(ct);
        }
        catch (ModelCatalogException ex)
        {
            lazyError = ex;
        }

        await Assert.That(lazyError).IsNotNull();
        await Assert.That(lazyError!.Message).IsEqualTo("the model catalog has a null entry");
        await Assert.That(lazy.IsLoaded).IsFalse();

        var startupHandler = new CatalogHttpHandler((_, _) => Json("""{"data":[{"id":"m"},null]}"""));
        ModelCatalogCache startup = CreateCatalog(startupHandler);
        ModelCatalogException? startupError = null;
        try
        {
            await startup.InitializeAsync(ct);
        }
        catch (ModelCatalogException ex)
        {
            startupError = ex;
        }

        await Assert.That(startupError).IsNotNull();
        await Assert.That(startupError!.Message).IsEqualTo("the model catalog has a null entry");
        await Assert.That(startup.IsLoaded).IsFalse();
    }

    [Test]
    [Timeout(10_000)]
    [Arguments("""{"data":[{"id":"\uD800"}]}""", "the model catalog has an id that is not valid UTF-16")]
    [Arguments("""{"data":[{"id":"m","vendor":"\uD800"}]}""", "the model catalog has a vendor that is not valid UTF-16")]
    [Arguments("""{"data":[{"id":"m","name":"\uDC00"}]}""", "the model catalog has a name that is not valid UTF-16")]
    [Arguments("""{"data":[{"id":"m","vendor":{"name":"\uD800"}}]}""", "the model catalog has a vendor that is not valid UTF-16")]
    [Arguments("""{"data":[{"id":"m","name":["\uDC00"]}]}""", "the model catalog has a name that is not valid UTF-16")]
    [Arguments("""{"data":[{"id":"m","vendor":{"\uD800":1}}]}""", "the model catalog has a vendor that is not valid UTF-16")]
    public async Task ALoneSurrogateInACatalogStringIsAControlledCatalogError(string body, string expectedMessage, CancellationToken ct)
    {
        var handler = new CatalogHttpHandler((_, _) => Json(body));
        ModelCatalogCache catalog = CreateCatalog(handler);
        ModelCatalogException? error = null;
        try
        {
            await catalog.GetModelsAsync(ct);
        }
        catch (ModelCatalogException ex)
        {
            error = ex;
        }

        await Assert.That(error).IsNotNull();
        await Assert.That(error!.Message).IsEqualTo(expectedMessage);
        await Assert.That(catalog.IsLoaded).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ALoneSurrogateInSupportedEndpointsIsAControlledCatalogError(CancellationToken ct)
    {
        var handler = new CatalogHttpHandler((_, _) =>
            Json("""{"data":[{"id":"m","supported_endpoints":["\uD800"]}]}"""));
        ModelCatalogCache catalog = CreateCatalog(handler);
        ModelCatalogException? error = null;
        try
        {
            await catalog.GetModelsAsync(ct);
        }
        catch (ModelCatalogException ex)
        {
            error = ex;
        }

        await Assert.That(error).IsNotNull();
        await Assert.That(error!.Message.StartsWith("the model catalog is not valid JSON:", StringComparison.Ordinal)).IsTrue();
        await Assert.That(error.Message.Contains("supported_endpoints", StringComparison.Ordinal)).IsTrue();
        await Assert.That(catalog.IsLoaded).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task LookupsUseLastDuplicateAndFirstNormalizedId(CancellationToken ct)
    {
        var handler = new CatalogHttpHandler((_, _) => Json(
            """{"data":[{"id":"a.b","name":"first"},{"id":"a-b","name":"dash"},{"id":"dup","name":"one"},{"id":"dup","name":"two"},{"id":"c.d","name":"dot"}]}"""));
        ModelCatalogCache catalog = CreateCatalog(handler);
        await catalog.InitializeAsync(ct);

        await Assert.That(catalog.FindById("dup")!.Name.GetString()).IsEqualTo("two");
        await Assert.That(catalog.FindByNormalizedId("a.b")).IsEqualTo("a.b");
        await Assert.That(catalog.FindByNormalizedId("a-b")).IsEqualTo("a-b");
        await Assert.That(catalog.FindByNormalizedId("a.b.c")).IsNull();
        await Assert.That(catalog.FindByNormalizedId("c-d")).IsEqualTo("c.d");
        await Assert.That(catalog.FindById("missing")).IsNull();
        await Assert.That(catalog.ModelIdSet!.Contains("dup")).IsTrue();
        await Assert.That(ModelCatalogCache.SupportsEndpoint(catalog.FindById("a.b")!, "/v1/messages")).IsFalse();
    }

    private static ModelCatalogCache CreateCatalog(
        CatalogHttpHandler handler,
        CatalogBearerSource? bearer = null,
        UpstreamRecoveryOptions? recovery = null,
        TimeProvider? timeProvider = null,
        TimeSpan? upstreamTimeout = null)
    {
        var factory = new CatalogHttpClientFactory(handler);
        return new ModelCatalogCache(
            new UpstreamDispatcher(factory, CopilotHeaders.FallbackEditorVersion, timeProvider ?? new FakeTimeProvider(),
                recovery: recovery, upstreamTimeout: upstreamTimeout),
            bearer ?? new CatalogBearerSource());
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };

    private sealed class CatalogBackoffClock : FakeTimeProvider
    {
        public TaskCompletionSource BackoffRegistered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = base.CreateTimer(callback, state, dueTime, period);
            if (dueTime == TimeSpan.FromSeconds(1))
            {
                BackoffRegistered.TrySetResult();
            }

            return timer;
        }
    }

    /// <summary>Delivers the body, then expires the deadline on the read that reports EOF.</summary>
    private sealed class DeadlineExpiringContent(byte[] body, FakeTimeProvider clock) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(body).AsTask();

        protected override Stream CreateContentReadStream(CancellationToken cancellationToken) =>
            new DeadlineExpiringStream(body, clock);

        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) =>
            Task.FromResult<Stream>(new DeadlineExpiringStream(body, clock));

        protected override bool TryComputeLength(out long length)
        {
            length = body.Length;
            return true;
        }
    }

    private sealed class DeadlineExpiringStream(byte[] body, FakeTimeProvider clock) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_position >= body.Length)
            {
                clock.Advance(TimeSpan.FromSeconds(3));
                return 0;
            }

            int count = Math.Min(buffer.Length, body.Length - _position);
            body.AsSpan(_position, count).CopyTo(buffer);
            _position += count;
            return count;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Read(buffer.Span));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
