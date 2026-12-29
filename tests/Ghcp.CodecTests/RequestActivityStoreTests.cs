using System.Text.Json;
using Ghcp.Features.RequestActivity;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class RequestActivityStoreTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 27, 0, 0, 0, TimeSpan.Zero);

    private static (RequestActivityStore Store, FakeTimeProvider Time) NewStore()
    {
        var time = new FakeTimeProvider(T0);
        return (new RequestActivityStore(time), time);
    }

    [Test]
    public async Task ActiveStartSanitizesAndRecordsAccount(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        store.Start("req-1", "team one!", "post", "/v1/messages", "claude bad model");

        ObservedRequest active = store.Snapshot().Active.Single();
        await Assert.That(active.RequestId).IsEqualTo("req-1");
        await Assert.That(active.AccountName).IsEqualTo("unknown");
        await Assert.That(active.Method).IsEqualTo("OTHER");
        await Assert.That(active.Endpoint).IsEqualTo("/v1/messages");
        await Assert.That(active.RequestedModel).IsEqualTo("invalid-model-id");
        await Assert.That(active.EffectiveModel).IsNull();
        await Assert.That(active.State).IsEqualTo(ObservedRequestState.InFlight);
        await Assert.That(active.StartedAt).IsEqualTo("2026-12-27T00:00:00.000Z");
        await Assert.That(active.DurationMs).IsEqualTo(0);
    }

    [Test]
    public async Task DuplicateStartIsIgnored(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        store.Start("req-1", "first", "GET", "/health");
        store.Start("req-1", "second", "POST", "/responses");

        RequestActivitySnapshot snapshot = store.Snapshot();
        await Assert.That(snapshot.Active.Count).IsEqualTo(1);
        await Assert.That(snapshot.Active[0].Endpoint).IsEqualTo("/health");
        await Assert.That(snapshot.Totals.Started).IsEqualTo(1);
    }

    [Test]
    public async Task RequestedModelIsSanitizedAndReplaced(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        store.Start("req-1", null, "POST", "/v1/messages");
        store.RecordRequestedModel("req-1", "claude-sonnet-4.5");
        await Assert.That(store.Snapshot().Active[0].RequestedModel).IsEqualTo("claude-sonnet-4.5");
        store.RecordRequestedModel("req-1", "bad model");
        await Assert.That(store.Snapshot().Active[0].RequestedModel).IsEqualTo("invalid-model-id");
    }

    [Test]
    public async Task ModelMappingRecordsTraceEffectiveModelAndEffects(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        store.Start("req-1", null, "POST", "/v1/messages");
        store.RecordModelMapping("req-1", new ObservedModelMapping(
            "claude-sonnet-4-5",
            [new ObservedModelTransform("AUTO_CORRECT", "claude-sonnet-4-5", "claude-sonnet-4.5")]));
        ObservedRequest active = store.Snapshot().Active[0];
        await Assert.That(active.RequestedModel).IsEqualTo("claude-sonnet-4-5");
        await Assert.That(active.EffectiveModel).IsEqualTo("claude-sonnet-4.5");
        await Assert.That(active.ModelTransforms.Single().Tag).IsEqualTo("AUTO_CORRECT");
        await Assert.That(active.Effects.Single().Id).IsEqualTo("model.auto_correct");
        await Assert.That(active.Effects.Single().Count).IsEqualTo(1);

        store.RecordModelMapping("req-1", new ObservedModelMapping(
            "claude-sonnet-4-5",
            [
                new ObservedModelTransform("AUTO_CORRECT", "claude-sonnet-4-5", "claude-sonnet-4.5"),
                new ObservedModelTransform("MODEL_RESOLVE", "claude-sonnet-4.5", "claude-opus-5.5"),
            ]));
        active = store.Snapshot().Active[0];
        await Assert.That(active.ModelTransforms.Count).IsEqualTo(2);
        await Assert.That(active.EffectiveModel).IsEqualTo("claude-opus-5.5");
        await Assert.That(active.Effects.Any(effect => effect.Id == "model.family_fallback")).IsTrue();
    }

    [Test]
    public async Task StrategyIsSanitizedAndStored(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        store.Start("req-1", null, "POST", "/v1/messages");
        store.RecordStrategy("req-1", "native-messages");
        await Assert.That(store.Snapshot().Active[0].SelectedStrategy).IsEqualTo("native-messages");
        store.RecordStrategy("req-1", "invalid strategy!");
        await Assert.That(store.Snapshot().Active[0].SelectedStrategy).IsEqualTo("unknown");
    }

    [Test]
    public async Task EffectBufferCommitAggregatesIntoCounts(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        store.Start("req-1", null, "POST", "/v1/messages");
        store.BeginEffectBuffer("req-1");
        store.RecordEffect("req-1", "messages.thinking_blocks_filtered");
        store.RecordEffect("req-1", "messages.thinking_blocks_filtered");
        await Assert.That(store.Snapshot().EffectCounts.Count).IsEqualTo(0);
        store.CommitEffectBuffer("req-1");
        RequestActivitySnapshot snapshot = store.Snapshot();
        await Assert.That(snapshot.EffectCounts["messages.thinking_blocks_filtered"]).IsEqualTo(2);
        await Assert.That(snapshot.Active[0].Effects.Single().Count).IsEqualTo(2);
    }

    [Test]
    public async Task EffectBufferDiscardDropsBufferedEffects(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        store.Start("req-1", null, "POST", "/v1/messages");
        store.BeginEffectBuffer("req-1");
        store.RecordEffect("req-1", "responses.phase_filtered");
        store.DiscardEffectBuffer("req-1");
        RequestActivitySnapshot snapshot = store.Snapshot();
        await Assert.That(snapshot.EffectCounts.Count).IsEqualTo(0);
        await Assert.That(snapshot.Active[0].Effects).IsEmpty();
    }

    [Test]
    public async Task EffectCountFloorsAndIgnoresNonPositive(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        store.Start("req-1", null, "POST", "/v1/messages");
        store.RecordEffect("req-1", "messages.thinking_blocks_filtered", 1.9);
        store.RecordEffect("req-1", "messages.thinking_blocks_filtered", 0);
        store.RecordEffect("req-1", "messages.thinking_blocks_filtered", -2);
        store.RecordEffect("req-1", "messages.thinking_blocks_filtered", double.NaN);
        RequestActivitySnapshot snapshot = store.Snapshot();
        await Assert.That(snapshot.EffectCounts["messages.thinking_blocks_filtered"]).IsEqualTo(1);
        await Assert.That(snapshot.Active[0].Effects.Single().Count).IsEqualTo(1);
    }

    [Test]
    public async Task ErrorSummaryIsSanitizedOnRecord(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        store.Start("req-1", null, "POST", "/v1/messages");
        store.RecordError("req-1", "HTTP 429 (rate_limit_error)");
        await Assert.That(store.Snapshot().Active[0].ErrorSummary).IsEqualTo("HTTP 429 (rate_limit_error)");
        store.RecordError("req-1", "raw secret upstream body");
        await Assert.That(store.Snapshot().Active[0].ErrorSummary).IsEqualTo("Unhandled proxy error");
    }

    [Test]
    public async Task MarkStreamingChangesActiveState(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        store.Start("req-1", null, "POST", "/v1/messages");
        store.MarkStreaming("req-1");
        await Assert.That(store.Snapshot().Active[0].State).IsEqualTo(ObservedRequestState.Streaming);
        store.MarkAborted("req-1");
        store.MarkStreaming("req-1");
        await Assert.That(store.Snapshot().Active[0].State).IsEqualTo(ObservedRequestState.Aborted);
    }

    [Test]
    public async Task CompleteActiveMovesToRecentAndCountsCompleted(CancellationToken ct)
    {
        (RequestActivityStore store, FakeTimeProvider time) = NewStore();
        store.Start("req-1", "default", "POST", "/v1/messages");
        time.Advance(TimeSpan.FromMilliseconds(250));
        ObservedRequest completed = store.Complete("req-1", 200)!;
        await Assert.That(completed.State).IsEqualTo(ObservedRequestState.Completed);
        await Assert.That(completed.Status).IsEqualTo(200);
        await Assert.That(completed.DurationMs).IsEqualTo(250);
        RequestActivitySnapshot snapshot = store.Snapshot();
        await Assert.That(snapshot.Active).IsEmpty();
        await Assert.That(snapshot.Recent.Single().RequestId).IsEqualTo("req-1");
        await Assert.That(snapshot.Totals).IsEqualTo(new RequestActivityTotals(1, 1, 0, 0));
    }

    [Test]
    public async Task StreamOwnedDefersCompletionAndKeepsFirstStatus(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        store.Start("req-1", null, "POST", "/v1/messages");
        store.MarkStreamOwned("req-1");
        await Assert.That(store.Complete("req-1", 500)).IsNull();
        await Assert.That(store.Complete("req-1", 200)).IsNull();
        await Assert.That(store.IsStreamOwned("req-1")).IsTrue();
        await Assert.That(store.Snapshot().Active.Single().State).IsEqualTo(ObservedRequestState.InFlight);
        ObservedRequest completed = store.CompleteStream("req-1")!;
        await Assert.That(completed.Status).IsEqualTo(500);
        await Assert.That(store.IsStreamOwned("req-1")).IsFalse();
    }

    [Test]
    public async Task CompleteStreamDefaultsTo200WhenHeadersNeverCompleted(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        store.Start("req-1", null, "POST", "/v1/messages");
        store.MarkStreamOwned("req-1");
        ObservedRequest completed = store.CompleteStream("req-1")!;
        await Assert.That(completed.Status).IsEqualTo(200);
        await Assert.That(completed.State).IsEqualTo(ObservedRequestState.Completed);
    }

    [Test]
    public async Task FailedAndAbortedClassification(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        store.Start("req-fail", null, "POST", "/v1/messages");
        ObservedRequest failed = store.Complete("req-fail", 400)!;
        await Assert.That(failed.State).IsEqualTo(ObservedRequestState.Failed);

        store.Start("req-err", null, "POST", "/v1/messages");
        store.RecordError("req-err", "HTTP 200 (response_failed)");
        ObservedRequest failedOn200 = store.Complete("req-err", 200)!;
        await Assert.That(failedOn200.State).IsEqualTo(ObservedRequestState.Failed);

        store.Start("req-abort", null, "POST", "/v1/messages");
        store.MarkAborted("req-abort");
        ObservedRequest aborted = store.Complete("req-abort", 200)!;
        await Assert.That(aborted.State).IsEqualTo(ObservedRequestState.Aborted);
        RequestActivitySnapshot snapshot = store.Snapshot();
        await Assert.That(snapshot.Totals).IsEqualTo(new RequestActivityTotals(3, 2, 2, 1));
    }

    [Test]
    public async Task MarkAbortedOnActiveSetsAbortedState(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        store.Start("req-1", null, "POST", "/v1/messages");
        store.MarkAborted("req-1");
        await Assert.That(store.Snapshot().Active[0].State).IsEqualTo(ObservedRequestState.Aborted);
        ObservedRequest aborted = store.Complete("req-1", 200)!;
        await Assert.That(aborted.State).IsEqualTo(ObservedRequestState.Aborted);
        await Assert.That(store.Snapshot().Totals.Aborted).IsEqualTo(1);
    }

    [Test]
    public async Task LateAbortReclassifiesCompletedRecentEntry(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        store.Start("req-1", null, "POST", "/v1/messages");
        store.Complete("req-1", 200);
        store.MarkAborted("req-1");
        ObservedRequest recent = store.Snapshot().Recent.Single();
        await Assert.That(recent.State).IsEqualTo(ObservedRequestState.Aborted);
        await Assert.That(store.Snapshot().Totals).IsEqualTo(new RequestActivityTotals(1, 0, 0, 1));
    }

    [Test]
    public async Task LateAbortDoesNotOverwriteFailed(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        store.Start("req-1", null, "POST", "/v1/messages");
        store.Complete("req-1", 500);
        store.MarkAborted("req-1");
        ObservedRequest recent = store.Snapshot().Recent.Single();
        await Assert.That(recent.State).IsEqualTo(ObservedRequestState.Failed);
        await Assert.That(store.Snapshot().Totals).IsEqualTo(new RequestActivityTotals(1, 1, 1, 0));
    }

    [Test]
    public async Task CompleteUnknownRequestIsNoOp(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        await Assert.That(store.Complete("missing", 200)).IsNull();
        await Assert.That(store.CompleteStream("missing")).IsNull();
        await Assert.That(store.Snapshot().Totals).IsEqualTo(new RequestActivityTotals(0, 0, 0, 0));
    }

    [Test]
    public async Task RingHardCapExactly256NewestFirst(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        for (int index = 0; index < 260; index++)
        {
            store.Start($"req-{index}", null, "GET", "/health");
            store.Complete($"req-{index}", 200);
        }

        RequestActivitySnapshot snapshot = store.Snapshot();
        await Assert.That(store.Capacity).IsEqualTo(256);
        int limit = RequestActivityStore.RecentRequestLimit;
        await Assert.That(limit).IsEqualTo(256);
        await Assert.That(snapshot.Recent.Count).IsEqualTo(256);
        await Assert.That(snapshot.Recent[0].RequestId).IsEqualTo("req-259");
        await Assert.That(snapshot.Recent[^1].RequestId).IsEqualTo("req-4");
    }

    [Test]
    public async Task ActiveIsSeparateFromRecentAndSnapshotOrdersNewestFirst(CancellationToken ct)
    {
        (RequestActivityStore store, FakeTimeProvider time) = NewStore();
        store.Start("old", null, "GET", "/health");
        time.Advance(TimeSpan.FromMilliseconds(10));
        store.Start("new", null, "GET", "/health");
        store.Complete("old", 200);
        store.Start("third", null, "GET", "/health");
        RequestActivitySnapshot snapshot = store.Snapshot();
        await Assert.That(snapshot.Active.Select(item => item.RequestId).SequenceEqual(["third", "new"])).IsTrue();
        await Assert.That(snapshot.Recent.Select(item => item.RequestId).SequenceEqual(["old"])).IsTrue();
    }

    [Test]
    public async Task SummaryAndResetClearStoreState(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        store.Start("req-1", null, "GET", "/health");
        store.RecordEffect("req-1", "recovery.retry");
        store.Complete("req-1", 200);
        RequestActivitySummary summary = store.Summary();
        await Assert.That(summary.Active).IsEqualTo(0);
        await Assert.That(summary.Recent).IsEqualTo(1);
        await Assert.That(summary.Totals).IsEqualTo(new RequestActivityTotals(1, 1, 0, 0));
        await Assert.That(summary.EffectCounts["recovery.retry"]).IsEqualTo(1);

        store.Reset();
        RequestActivitySnapshot snapshot = store.Snapshot();
        await Assert.That(snapshot.Active).IsEmpty();
        await Assert.That(snapshot.Recent).IsEmpty();
        await Assert.That(snapshot.Totals).IsEqualTo(new RequestActivityTotals(0, 0, 0, 0));
        await Assert.That(snapshot.EffectCounts.Count).IsEqualTo(0);

        store.Start("req-cap", null, "POST", "/v1/messages");
        for (int index = 0; index < RequestActivityStore.MaxDynamicEffectIds + 2; index++)
        {
            store.RecordEffect("req-cap", $"lossy_field_ignored:key{index}");
        }

        RequestActivitySnapshot capped = store.Snapshot();
        int distinctDynamic = capped.EffectCounts.Keys.Count(static key => key != RequestActivityStore.DynamicEffectOverflowId);
        await Assert.That(distinctDynamic).IsEqualTo(RequestActivityStore.MaxDynamicEffectIds);
        await Assert.That(capped.EffectCounts[RequestActivityStore.DynamicEffectOverflowId]).IsEqualTo(2);
        await Assert.That(capped.EffectCounts.ContainsKey("lossy_field_ignored:key256")).IsFalse();
        await Assert.That(capped.Active.Single().Effects.Count).IsEqualTo(RequestActivityStore.MaxDynamicEffectIds + 1);
    }

    [Test]
    public async Task SnapshotArraysAreClonedFromStoredEntries(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        store.Start("req-1", null, "POST", "/v1/messages");
        store.RecordModelMapping("req-1", new ObservedModelMapping(
            "m",
            [new ObservedModelTransform("AUTO_CORRECT", "m", "m2")]));
        store.RecordEffect("req-1", "model.auto_correct");
        store.RecordError("req-1", "Upstream timeout");
        store.Complete("req-1", 504);
        RequestActivitySnapshot first = store.Snapshot();
        await Assert.That(ReferenceEquals(first.Recent[0].ModelTransforms, store.Snapshot().Recent[0].ModelTransforms)).IsFalse();
        await Assert.That(ReferenceEquals(first.Recent[0].Effects, store.Snapshot().Recent[0].Effects)).IsFalse();
        await Assert.That(first.Recent[0].ErrorSummary).IsEqualTo("Upstream timeout");
    }

    [Test]
    public async Task ConcurrentLifecyclesAndSnapshotsKeepTotalsExact(CancellationToken ct)
    {
        (RequestActivityStore store, _) = NewStore();
        const int Workers = 16;
        const int PerWorker = 100;
        long observedStarted = 0;
        var reader = Task.Run(
            async () =>
            {
                for (int round = 0; round < 200; round++)
                {
                    RequestActivitySummary summary = store.Summary();
                    await Assert.That(summary.Totals.Started >= observedStarted).IsTrue();
                    observedStarted = summary.Totals.Started;
                }
            },
            ct);

        Task[] writers = Enumerable.Range(0, Workers)
            .Select(worker => Task.Run(
                () =>
                {
                    for (int index = 0; index < PerWorker; index++)
                    {
                        string id = $"w{worker}-{index}";
                        store.Start(id, null, "POST", "/v1/messages");
                        store.RecordEffect(id, "messages.thinking_blocks_filtered");
                        store.MarkStreamOwned(id);
                        store.CompleteStream(id, 200);
                    }
                },
                ct))
            .ToArray();

        await Task.WhenAll(writers);
        await reader;
        RequestActivitySnapshot snapshot = store.Snapshot();
        int requests = Workers * PerWorker;
        await Assert.That(snapshot.Totals).IsEqualTo(new RequestActivityTotals(requests, requests, 0, 0));
        await Assert.That(snapshot.Active).IsEmpty();
        await Assert.That(snapshot.Recent.Count).IsEqualTo(RequestActivityStore.RecentRequestLimit);
        await Assert.That(snapshot.EffectCounts["messages.thinking_blocks_filtered"]).IsEqualTo(requests);
    }
}
