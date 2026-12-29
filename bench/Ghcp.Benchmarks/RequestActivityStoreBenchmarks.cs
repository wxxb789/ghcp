using System.Globalization;
using BenchmarkDotNet.Attributes;
using Ghcp.Features.RequestActivity;

namespace Ghcp.Benchmarks;

/// <summary>
/// Goal 0023 phase B: one request's activity-store lifecycle (start, model/strategy, a buffered
/// effect pair, streaming/stream-owned transitions, completion) as the request path drives it.
/// The single-thread row shows the fixed per-request cost; the parallel row exposes the store-wide
/// monitor contention that made the old implementation 40.8 % of S1 on-CPU at c=32.
/// </summary>
[MemoryDiagnoser]
public class RequestActivityStoreBenchmarks
{
    private const int ParallelRequests = 32;

    private RequestActivityStore _store = null!;
    private int _sequence;

    [GlobalSetup]
    public void Setup() => _store = new RequestActivityStore();

    [Benchmark]
    public void SingleRequestCycle() => Cycle();

    [Benchmark]
    public void Parallel32RequestCycles() =>
        Parallel.For(0, ParallelRequests, _ => Cycle());

    private void Cycle()
    {
        string id = "req-" + (++_sequence).ToString(CultureInfo.InvariantCulture);
        _store.Start(id, "default", "POST", "/v1/messages", "claude-sonnet-4.5");
        _store.RecordRequestedModel(id, "claude-sonnet-4.5");
        _store.RecordStrategy(id, "native-messages");
        _store.BeginEffectBuffer(id);
        _store.RecordEffect(id, "messages.thinking_blocks_filtered");
        _store.RecordEffect(id, "strategy.native_messages");
        _store.CommitEffectBuffer(id);
        _store.MarkStreaming(id);
        _store.MarkStreamOwned(id);
        _ = _store.IsStreamOwned(id);
        _ = _store.CompleteStream(id, 200);
    }
}
