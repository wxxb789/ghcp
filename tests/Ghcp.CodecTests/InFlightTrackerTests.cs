using System.Diagnostics;
using Ghcp.TestEgress;
using Microsoft.Extensions.Time.Testing;

namespace Ghcp.CodecTests;

public sealed class InFlightTrackerTests
{
    [Test]
    public async Task StopDuringWaitIsClassified()
    {
        var time = new FakeTimeProvider();
        var tracker = new InFlightTracker(time);
        using var activity = Start("192.0.2.1");
        const string test = "Ghcp.CodecTests.InFlightTrackerTests.StopDuringWaitIsClassified";

        tracker.Begin(activity, test);
        var wait = tracker.WaitForEmptyAsync();
        time.Advance(TimeSpan.FromMilliseconds(100));
        activity.Stop();

        var violation = tracker.Complete(activity);
        await wait;

        await Assert.That(violation).IsNotNull();
        await Assert.That(violation!.Kind).IsEqualTo(EgressKind.Connect);
        await Assert.That(violation.Test).IsEqualTo(test);
        await Assert.That($"{violation.Address}:{violation.Port}").IsEqualTo("192.0.2.1:9");
        await Assert.That(tracker.PendingViolations()).IsEmpty();
    }

    [Test]
    public async Task StillInFlightAfterBoundIsPending()
    {
        var time = new FakeTimeProvider();
        var tracker = new InFlightTracker(time);
        using var activity = Start("192.0.2.1");
        const string test = "Ghcp.CodecTests.InFlightTrackerTests.StillInFlightAfterBoundIsPending";

        tracker.Begin(activity, test);
        var wait = tracker.WaitForEmptyAsync();
        time.Advance(TimeSpan.FromMilliseconds(250));
        await wait;

        var pending = tracker.PendingViolations();

        await Assert.That(pending.Count).IsEqualTo(1);
        await Assert.That(pending[0].Kind).IsEqualTo(EgressKind.Pending);
        await Assert.That(pending[0].Test).IsEqualTo(test);
        await Assert.That(pending[0].Address).IsEqualTo("unknown, never completed");
        await Assert.That(tracker.Count).IsEqualTo(1);

        activity.Stop();
        tracker.Complete(activity);
    }

    private static Activity Start(string address)
    {
        var activity = new Activity(EgressClassifier.ConnectOperation);
        activity.SetTag("network.transport", "tcp");
        activity.SetTag("network.peer.address", address);
        activity.SetTag("network.peer.port", 9);
        return activity.Start();
    }
}
