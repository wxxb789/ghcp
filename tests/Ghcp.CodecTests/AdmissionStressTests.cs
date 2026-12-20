using System.Globalization;
using System.Net;
using Ghcp.Features.CopilotRequestHeaders;
using Ghcp.Features.UpstreamAdmission;
using Ghcp.Features.UpstreamDispatch;
using Ghcp.Kernel.UpstreamCredentials;

namespace Ghcp.CodecTests;

public sealed class AdmissionStressTests
{
    private const int RequestCount = 64;
    private const int Concurrency = 10;
    private const string PathPrefix = "/admission-test/";

    [Test, Timeout(10_000)]
    [Arguments(42, 1)]
    [Arguments(3811, 3)]
    [Arguments(15429, 5)]
    public async Task ParallelDispatchPreservesAdmissionInvariants(int seed, int modelCount, CancellationToken ct)
    {
        var random = new Random(seed);
        var bearer = new LoopbackBearer();
        string[] models = [.. Enumerable.Range(0, modelCount).Select(static i => $"model-{i}")];
        int[] releaseOrder = [.. Enumerable.Range(0, RequestCount)];
        for (int iteration = 0; iteration < 50; iteration++)
        {
            var observer = new AdmissionLog();
            using var queue = new UpstreamAdmissionQueue(concurrency: Concurrency, observer: observer);
            using var handler = new GatedUpstream();
            using var client = new HttpClient(handler, disposeHandler: false);
            var dispatcher = new UpstreamDispatcher(new SingleClient(client), CopilotHeaders.FallbackEditorVersion,
                admission: queue, upstreamTimeout: TimeSpan.Zero);
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var operations = new Task[RequestCount];
            for (int id = 0; id < operations.Length; id++)
            {
                int request = id;
                operations[id] = Task.Run(async () =>
                {
                    await start.Task.WaitAsync(ct);
                    using var exchange = await dispatcher.SendAsync(new UpstreamAttempt(
                        bearer, HttpMethod.Get, PathPrefix + request.ToString(CultureInfo.InvariantCulture),
                        null, null, UpstreamRetryClass.None, models[request % modelCount]), ct);
                }, ct);
            }

            start.SetResult();
            await observer.AllArrived.Task.WaitAsync(ct);
            random.Shuffle(releaseOrder.AsSpan());
            foreach (int id in releaseOrder)
            {
                handler.Gates[id].SetResult();
            }

            await Task.WhenAll(operations).WaitAsync(ct);

            List<AdmissionEvent> events = observer.Events;
            AdmissionEvent[] grants = [.. events.Where(static e => e.Kind == AdmissionEventKind.Granted)];
            await Assert.That(events.Max(static e => e.Active)).IsEqualTo(Concurrency);
            await Assert.That(grants.Select(static e => e.RequestSequence).Distinct().Count()).IsEqualTo(RequestCount);
            await Assert.That(grants.Select(static e => e.GrantSequence).SequenceEqual(
                Enumerable.Range(1, RequestCount).Select(static n => (long)n))).IsTrue();
            await Assert.That(handler.Fetches.All(static n => n == 1)).IsTrue();
            foreach (string model in models)
            {
                long[] enqueueOrder = [.. events.Where(e => e.Kind == AdmissionEventKind.Queued && e.EffectiveModel == model)
                    .Select(static e => e.RequestSequence)];
                var queued = new HashSet<long>(enqueueOrder);
                await Assert.That(grants.Where(e => queued.Contains(e.RequestSequence))
                    .Select(static e => e.RequestSequence).SequenceEqual(enqueueOrder)).IsTrue();
            }

            await Assert.That(queue.Snapshot().Pending).IsEqualTo(0);
            await Assert.That(queue.Snapshot().Active).IsEqualTo(0);
        }
    }

    private sealed class AdmissionLog : IUpstreamAdmissionObserver
    {
        public List<AdmissionEvent> Events { get; } = new(2 * RequestCount);
        public TaskCompletionSource AllArrived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void OnEvent(AdmissionEvent admissionEvent)
        {
            Events.Add(admissionEvent);
            // With the mock gates closed, each arrival emits only Granted or Queued, not both.
            if (Events.Count == RequestCount)
            {
                AllArrived.SetResult();
            }
        }
    }

    private sealed class GatedUpstream : HttpMessageHandler
    {
        public TaskCompletionSource[] Gates { get; } = [.. Enumerable.Range(0, RequestCount)
            .Select(static _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))];

        public int[] Fetches { get; } = new int[RequestCount];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            int id = int.Parse(request.RequestUri!.AbsolutePath.AsSpan(PathPrefix.Length), CultureInfo.InvariantCulture);
            Interlocked.Increment(ref Fetches[id]);
            await Gates[id].Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class SingleClient(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class LoopbackBearer : IUpstreamBearerSource
    {
        private readonly UpstreamBearer _bearer = new(new Uri("http://127.0.0.1/"), "admission-test", DateTimeOffset.MaxValue);

        public string CurrentToken => _bearer.Token;

        public ValueTask<UpstreamBearer> GetBearerAsync(CancellationToken cancellationToken) => ValueTask.FromResult(_bearer);

        public ValueTask<UpstreamBearer?> RefreshAfterUnauthorizedAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<UpstreamBearer?>(null);
    }
}
