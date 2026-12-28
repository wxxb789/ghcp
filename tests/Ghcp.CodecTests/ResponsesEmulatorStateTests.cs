using System.Text.Json.Nodes;
using Ghcp.Features.ResponsesEmulator;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class ResponsesEmulatorStateTests
{
    private static readonly DateTimeOffset T0 = ResponsesEmulatorFixture.Start;

    private static FakeTimeProvider Clock() => new(T0);

    private static JsonObject Response(string id, string? conversation = null, string model = "m")
    {
        var response = new JsonObject
        {
            ["id"] = id,
            ["object"] = "response",
            ["status"] = "completed",
            ["model"] = model,
            ["output"] = new JsonArray(),
        };
        if (conversation is not null)
        {
            response["conversation"] = new JsonObject { ["id"] = conversation };
        }

        return response;
    }

    private static JsonArray Items(string text)
    {
        var items = new JsonArray();
        ResponsesEmulatorJson.Add(items, new JsonObject
        {
            ["type"] = "message",
            ["role"] = "user",
            ["content"] = text,
        });
        return items;
    }

    private static ResponsesEmulatorState State(
        TimeProvider? clock = null,
        int ttl = 14400,
        int max = ResponsesEmulatorState.DefaultMaxTotalEntries) =>
        ResponsesEmulatorFixture.CreateState(clock ?? Clock(), ttl, max);

    [Test]
    public async Task ClonesStoredResponsesAndInputItemsOnReadAndWrite(CancellationToken ct)
    {
        ResponsesEmulatorState state = State();
        JsonObject response = Response("r1", "c1");
        state.SetResponse(response);
        response["model"] = "mutated";
        JsonObject? read = state.GetResponse("r1");
        await Assert.That(read).IsNotNull();
        await Assert.That(read!["model"]!.GetValue<string>()).IsEqualTo("m");
        read!["model"] = "read-mutated";
        await Assert.That(state.GetResponse("r1")!["model"]!.GetValue<string>()).IsEqualTo("m");

        JsonArray items = new();
        ResponsesEmulatorJson.Add(items, new JsonObject { ["type"] = "message", ["role"] = "user", ["content"] = "hi" });
        state.SetInputItems("r1", items);
        ((JsonObject)items[0]!)["content"] = "changed";
        JsonArray? readItems = state.GetInputItems("r1");
        await Assert.That(readItems).IsNotNull();
        await Assert.That(readItems![0]!["content"]!.GetValue<string>()).IsEqualTo("hi");
        ((JsonObject)readItems[0]!)["content"] = "changed-read";
        await Assert.That(state.GetInputItems("r1")![0]!["content"]!.GetValue<string>()).IsEqualTo("hi");
    }

    [Test]
    public async Task TracksConversationHeadsAndClearsThemWhenHeadIsDeleted(CancellationToken ct)
    {
        ResponsesEmulatorState state = State();
        state.SetResponse(Response("r1", "c1"));
        await Assert.That(state.GetConversationHead("c1")).IsEqualTo("r1");
        await Assert.That(state.GetConversation("c1")).IsNotNull();
        state.DeleteResponse("r1");
        await Assert.That(state.GetConversationHead("c1")).IsNull();
        await Assert.That(state.GetConversation("c1")).IsNotNull();
        await Assert.That(state.GetResponse("r1")).IsNull();
    }

    [Test]
    public async Task DeletingNonHeadResponseKeepsConversationHead(CancellationToken ct)
    {
        ResponsesEmulatorState state = State();
        state.SetResponse(Response("r1", "c1"));
        state.SetResponse(Response("r2", "c1"));
        await Assert.That(state.GetConversationHead("c1")).IsEqualTo("r2");
        state.DeleteResponse("r1");
        await Assert.That(state.GetConversationHead("c1")).IsEqualTo("r2");
        state.DeleteResponse("r2");
        await Assert.That(state.GetConversationHead("c1")).IsNull();
    }

    [Test]
    public async Task DeletionFlagsHideEntriesAndExpireWithTtl(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(T0);
        ResponsesEmulatorState state = State(clock, ttl: 10);
        state.SetResponse(Response("r1", "c1"));
        state.SetInputItems("r1", Items("hi"));
        state.DeleteResponse("r1");
        ResponsesEmulatorDeletionFlag? responseFlag = state.GetDeletionFlag(ResponsesEmulatorDeletionKind.Response, "r1");
        ResponsesEmulatorDeletionFlag? itemFlag = state.GetDeletionFlag(ResponsesEmulatorDeletionKind.InputItems, "r1");
        await Assert.That(responseFlag).IsNotNull();
        await Assert.That(responseFlag!.Value.Deleted).IsTrue();
        await Assert.That(responseFlag.Value.DeletedAt).IsEqualTo(T0.ToUnixTimeMilliseconds());
        await Assert.That(responseFlag.Value.ExpiresAt).IsEqualTo(T0.ToUnixTimeMilliseconds() + 10_000);
        await Assert.That(itemFlag).IsEqualTo(responseFlag);
        await Assert.That(state.GetResponse("r1")).IsNull();
        await Assert.That(state.GetInputItems("r1")).IsNull();

        clock.Advance(TimeSpan.FromMilliseconds(9_999));
        await Assert.That(state.GetDeletionFlag(ResponsesEmulatorDeletionKind.Response, "r1")).IsNotNull();
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await Assert.That(state.GetDeletionFlag(ResponsesEmulatorDeletionKind.Response, "r1")).IsNull();
        await Assert.That(state.GetDeletionFlag(ResponsesEmulatorDeletionKind.InputItems, "r1")).IsNull();
    }

    [Test]
    public async Task EntriesExpireAtTtlBoundaryAndReadDeletesThem(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(T0);
        ResponsesEmulatorState state = State(clock, ttl: 5);
        state.SetResponse(Response("r1", "c1"));
        state.SetInputItems("r1", Items("hi"));
        await Assert.That(state.GetResponse("r1")).IsNotNull();
        clock.Advance(TimeSpan.FromMilliseconds(4_999));
        await Assert.That(state.GetResponse("r1")).IsNotNull();
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await Assert.That(state.GetResponse("r1")).IsNull();
        await Assert.That(state.GetInputItems("r1")).IsNull();
        await Assert.That(state.GetConversation("c1")).IsNull();
        await Assert.That(state.GetConversationHead("c1")).IsNull();
        await Assert.That(state.Snapshot().Responses).IsEqualTo(0);
        await Assert.That(state.TotalEntries).IsEqualTo(0);
    }

    [Test]
    public async Task PerWriteTtlOverrideFloorsAndFallsBackOnInvalidValue(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(T0);
        ResponsesEmulatorState state = State(clock, ttl: 10);
        state.SetInputItems("floored", Items("a"), 3.9);
        state.SetInputItems("zero", Items("b"), 0);
        state.SetInputItems("negative", Items("c"), -1);
        state.SetInputItems("nan", Items("d"), double.NaN);
        state.SetInputItems("infinite", Items("e"), double.PositiveInfinity);

        clock.Advance(TimeSpan.FromMilliseconds(3_000));
        await Assert.That(state.GetInputItems("floored")).IsNull();
        await Assert.That(state.GetInputItems("zero")).IsNotNull();
        await Assert.That(state.GetInputItems("negative")).IsNotNull();
        await Assert.That(state.GetInputItems("nan")).IsNotNull();
        await Assert.That(state.GetInputItems("infinite")).IsNotNull();

        clock.Advance(TimeSpan.FromMilliseconds(6_999));
        await Assert.That(state.GetInputItems("zero")).IsNotNull();
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await Assert.That(state.GetInputItems("zero")).IsNull();
        await Assert.That(state.GetInputItems("negative")).IsNull();
        await Assert.That(state.GetInputItems("nan")).IsNull();
        await Assert.That(state.GetInputItems("infinite")).IsNull();
    }

    [Test]
    public async Task CapPrunesExpiredEntriesBeforeEvicting(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(T0);
        ResponsesEmulatorState state = State(clock, ttl: 5, max: 4);
        state.SetResponse(Response("r1", "c1"));
        await Assert.That(state.TotalEntries).IsEqualTo(3);
        clock.Advance(TimeSpan.FromMilliseconds(5_000));
        state.SetResponse(Response("r2", "c2"));
        await Assert.That(state.TotalEntries).IsEqualTo(3);
        await Assert.That(state.GetResponse("r2")).IsNotNull();
        await Assert.That(state.GetConversation("c2")).IsNotNull();
        await Assert.That(state.GetConversationHead("c2")).IsEqualTo("r2");
        await Assert.That(state.GetResponse("r1")).IsNull();
    }

    [Test]
    public async Task CapEvictsOldestExpiryFromLargestMap(CancellationToken ct)
    {
        ResponsesEmulatorState state = State(ttl: 100, max: 5);
        state.SetInputItems("i1", Items("1"), 10);
        state.SetInputItems("i2", Items("2"), 20);
        state.SetInputItems("i3", Items("3"), 30);
        state.SetConversation(new JsonObject { ["id"] = "c1" }, 10);
        state.SetConversationHead("c1", "r1", 10);
        await Assert.That(state.TotalEntries).IsEqualTo(5);
        state.SetInputItems("i4", Items("4"), 30);
        await Assert.That(state.TotalEntries).IsEqualTo(5);
        await Assert.That(state.GetInputItems("i1")).IsNull();
        await Assert.That(state.GetInputItems("i2")).IsNotNull();
        await Assert.That(state.GetInputItems("i3")).IsNotNull();
        await Assert.That(state.GetInputItems("i4")).IsNotNull();
        await Assert.That(state.GetConversation("c1")).IsNotNull();

        ResponsesEmulatorState tied = State(ttl: 100, max: 3);
        tied.SetInputItems("a", Items("a"), 10);
        tied.SetInputItems("b", Items("b"), 10);
        tied.SetInputItems("c", Items("c"), 20);
        tied.SetInputItems("d", Items("d"), 20);
        await Assert.That(tied.GetInputItems("a")).IsNull();
        await Assert.That(tied.GetInputItems("b")).IsNotNull();
        await Assert.That(tied.GetInputItems("c")).IsNotNull();
        await Assert.That(tied.GetInputItems("d")).IsNotNull();
    }

    [Test]
    public async Task CapSkipsEnforcementForExistingKeyUpdates(CancellationToken ct)
    {
        ResponsesEmulatorState state = State(ttl: 100, max: 4);
        state.SetResponse(Response("r1", "c1"));
        state.SetInputItems("r1", Items("first"));
        await Assert.That(state.TotalEntries).IsEqualTo(4);
        state.SetResponse(Response("r1", "c1", "updated"));
        state.SetInputItems("r1", Items("updated"));
        await Assert.That(state.TotalEntries).IsEqualTo(4);
        await Assert.That(state.GetResponse("r1")!["model"]!.GetValue<string>()).IsEqualTo("updated");
        await Assert.That(state.GetInputItems("r1")![0]!["content"]!.GetValue<string>()).IsEqualTo("updated");
        await Assert.That(state.GetConversation("c1")).IsNotNull();
        await Assert.That(state.GetConversationHead("c1")).IsEqualTo("r1");
    }

    [Test]
    public async Task CapCountsDeletionFlagsAndEvicts(CancellationToken ct)
    {
        ResponsesEmulatorState state = State(ttl: 100, max: 4);
        state.SetResponse(Response("r1", "c1"));
        state.DeleteResponse("r1");
        await Assert.That(state.Snapshot().Deletions).IsEqualTo(2);
        state.DeleteResponse("r2");
        await Assert.That(state.TotalEntries).IsLessThanOrEqualTo(4);
        await Assert.That(state.Snapshot().Deletions).IsEqualTo(3);
        await Assert.That(state.GetDeletionFlag(ResponsesEmulatorDeletionKind.Response, "r1")).IsNull();
        await Assert.That(state.GetDeletionFlag(ResponsesEmulatorDeletionKind.Response, "r2")).IsNotNull();
        await Assert.That(state.GetDeletionFlag(ResponsesEmulatorDeletionKind.InputItems, "r2")).IsNotNull();
        await Assert.That(state.GetConversation("c1")).IsNotNull();
    }

    [Test]
    public async Task TwentyThousandInsertsStayWithinTenThousandEntries(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(T0);
        ResponsesEmulatorState state = State(clock);
        int maximum = 0;
        for (int index = 0; index < 20_000; index++)
        {
            state.SetResponse(Response($"r{index}", $"c{index}"));
            int total = state.TotalEntries;
            ResponsesEmulatorSnapshot snapshot = state.Snapshot();
            int summed = snapshot.Responses + snapshot.Conversations + snapshot.ConversationHeads
                + snapshot.InputItems + snapshot.Deletions;
            maximum = Math.Max(maximum, Math.Max(total, summed));
            if (total > ResponsesEmulatorState.DefaultMaxTotalEntries || summed > ResponsesEmulatorState.DefaultMaxTotalEntries)
            {
                break;
            }
        }

        await Assert.That(maximum).IsLessThanOrEqualTo(ResponsesEmulatorState.DefaultMaxTotalEntries);
        await Assert.That(state.TotalEntries).IsLessThanOrEqualTo(ResponsesEmulatorState.DefaultMaxTotalEntries);
        await Assert.That(state.TotalEntries).IsGreaterThan(0);
    }

    [Test]
    public async Task SnapshotPrunesExpiredAndSumsAllSixMaps(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(T0);
        ResponsesEmulatorState state = State(clock, ttl: 5);
        state.SetResponse(Response("r1", "c1"));
        state.SetInputItems("r1", Items("a"));
        state.SetResponse(Response("r2", "c2"), ttlSeconds: 20);
        state.DeleteResponse("r3");
        ResponsesEmulatorSnapshot first = state.Snapshot();
        await Assert.That(first).IsEqualTo(new ResponsesEmulatorSnapshot(2, 2, 2, 1, 2));
        clock.Advance(TimeSpan.FromMilliseconds(5_000));
        ResponsesEmulatorSnapshot second = state.Snapshot();
        await Assert.That(second).IsEqualTo(new ResponsesEmulatorSnapshot(1, 1, 1, 0, 0));
        clock.Advance(TimeSpan.FromMilliseconds(15_000));
        ResponsesEmulatorSnapshot third = state.Snapshot();
        await Assert.That(third).IsEqualTo(new ResponsesEmulatorSnapshot(0, 0, 0, 0, 0));
    }

    [Test]
    public async Task ClearEmptiesEveryMapAndStopsSweep(CancellationToken ct)
    {
        var clock = new TrackingClock();
        ResponsesEmulatorState state = State(clock, ttl: 30);
        state.SetResponse(Response("r1", "c1"));
        state.SetInputItems("r1", Items("a"));
        await Assert.That(clock.CreatedTimers).IsEqualTo(1);
        await Assert.That(clock.ActiveTimers).IsEqualTo(1);
        state.Clear();
        await Assert.That(state.TotalEntries).IsEqualTo(0);
        await Assert.That(state.Snapshot()).IsEqualTo(new ResponsesEmulatorSnapshot(0, 0, 0, 0, 0));
        await Assert.That(clock.ActiveTimers).IsEqualTo(0);
        clock.Advance(TimeSpan.FromSeconds(60));
        await Assert.That(clock.ActiveTimers).IsEqualTo(0);
    }

    [Test]
    public async Task SweepArmsLazilyOnFirstWriteAndPrunesEverySixtySeconds(CancellationToken ct)
    {
        var clock = new TrackingClock();
        ResponsesEmulatorState state = State(clock, ttl: 30);
        await Assert.That(clock.CreatedTimers).IsEqualTo(0);
        state.SetResponse(Response("r1", "c1"));
        await Assert.That(clock.CreatedTimers).IsEqualTo(1);
        await Assert.That(clock.ActiveTimers).IsEqualTo(1);
        clock.Advance(TimeSpan.FromSeconds(30));
        await Assert.That(state.TotalEntries).IsEqualTo(3);
        clock.Advance(TimeSpan.FromSeconds(30));
        await Assert.That(state.TotalEntries).IsEqualTo(0);
        await Assert.That(state.Snapshot()).IsEqualTo(new ResponsesEmulatorSnapshot(0, 0, 0, 0, 0));
    }

    [Test]
    public async Task SweepRearmsAfterClearAndStopsWhenCleared(CancellationToken ct)
    {
        var clock = new TrackingClock();
        ResponsesEmulatorState state = State(clock, ttl: 30);
        state.SetResponse(Response("r1", "c1"));
        await Assert.That(clock.CreatedTimers).IsEqualTo(1);
        state.Clear();
        await Assert.That(clock.ActiveTimers).IsEqualTo(0);
        state.SetInputItems("r2", Items("again"));
        await Assert.That(clock.CreatedTimers).IsEqualTo(2);
        await Assert.That(clock.ActiveTimers).IsEqualTo(1);
        clock.Advance(TimeSpan.FromSeconds(60));
        await Assert.That(state.TotalEntries).IsEqualTo(0);
        state.Clear();
        await Assert.That(clock.ActiveTimers).IsEqualTo(0);
        await Assert.That(state.TotalEntries).IsEqualTo(0);
    }

    [Test]
    public async Task SeparateStateInstancesAreIsolated(CancellationToken ct)
    {
        var clock = new FakeTimeProvider(T0);
        ResponsesEmulatorState first = State(clock);
        ResponsesEmulatorState second = State(clock);
        first.SetResponse(Response("r1", "c1"));
        first.SetInputItems("r1", Items("first"));
        await Assert.That(first.GetResponse("r1")).IsNotNull();
        await Assert.That(second.GetResponse("r1")).IsNull();
        await Assert.That(second.GetConversation("c1")).IsNull();
        await Assert.That(second.GetInputItems("r1")).IsNull();
        second.SetResponse(Response("r2", "c2"));
        await Assert.That(first.GetResponse("r2")).IsNull();
        first.Clear();
        await Assert.That(second.GetResponse("r2")).IsNotNull();
        await Assert.That(second.GetConversationHead("c2")).IsEqualTo("r2");
    }

    private sealed class TrackingClock : FakeTimeProvider
    {
        private int _created;
        private int _active;

        public TrackingClock()
            : base(T0)
        {
        }

        public int CreatedTimers => _created;

        public int ActiveTimers => _active;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer inner = base.CreateTimer(callback, state, dueTime, period);
            _created++;
            _active++;
            return new TrackingTimer(inner, () => _active--);
        }
    }

    private sealed class TrackingTimer : ITimer
    {
        private readonly ITimer _inner;
        private readonly Action _disposed;
        private int _active = 1;

        public TrackingTimer(ITimer inner, Action disposed)
        {
            _inner = inner;
            _disposed = disposed;
        }

        public bool Change(TimeSpan dueTime, TimeSpan period) => _inner.Change(dueTime, period);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _active, 0) == 1)
            {
                _disposed();
            }

            _inner.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
