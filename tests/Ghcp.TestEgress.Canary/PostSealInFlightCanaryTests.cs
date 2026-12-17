using System.Diagnostics;

namespace Ghcp.TestEgress.Canary;

/// <summary>
/// A connect that starts after the session seal and never stops: the process must judge it from the live
/// activity's tags at exit, print the EGRESS line and fail fast, so a start whose stop never arrives cannot
/// escape the guard. The activity is created on the runtime's source with the peer tags the runtime writes
/// right after the start callback, and no packet is sent, so the case behaves the same on every RID and
/// inside the denied namespace. The attempt comes from a foreground thread that waits for the detector's
/// seal signal, so it is provably after the seal and the process cannot exit before it runs.
/// </summary>
public sealed class PostSealInFlightCanaryTests
{
    private static readonly ActivitySource Source = new(EgressClassifier.SocketsSource);
    private static Activity? _neverStopped;

    [Test]
    [Explicit]
    public void ConnectAfterSealThatNeverStopsFailsTheProcess()
    {
        if (typeof(EgressClassifier).Assembly.GetType("Ghcp.TestEgress.TestEgressDetector", false) is null)
        {
            return;
        }

        ReportSeal.StartAfterSeal(
            "post-seal-inflight",
            () =>
            {
                var activity = Source.StartActivity(EgressClassifier.ConnectOperation);

                if (activity is null)
                {
                    throw new InvalidOperationException("the detector no longer samples the connect source");
                }

                activity.SetTag("network.transport", "tcp");
                activity.SetTag("network.peer.address", "192.0.2.1");
                activity.SetTag("network.peer.port", 9);
                _neverStopped = activity;
            }
        );
    }
}
