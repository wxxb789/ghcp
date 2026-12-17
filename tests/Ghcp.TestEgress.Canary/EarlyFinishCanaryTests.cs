using System.Diagnostics;
using System.Net.Sockets;
using System.Reflection;

namespace Ghcp.TestEgress.Canary;

/// <summary>
/// Ends the session early through reflection and proves both halves of the seal-window rule with a gate the
/// finalization self-check awaits: an activity that starts in that window and never stops is reported
/// pending, and a start after the report is sealed is itself a violation that fails the next session-end
/// call. Then it makes the carve-out attempt and drains its own violations, exactly the bypass the review
/// used; without a detector no session method exists and the test passes.
/// </summary>
public sealed class EarlyFinishCanaryTests
{
    private const string Address = "192.0.2.1";
    private const int Port = 9;
    private static readonly TimeSpan Bound = TimeSpan.FromMilliseconds(500);

    [Test]
    [Explicit]
    public async Task EndSessionEarlyCannotHideViolation()
    {
        var detector = typeof(TestEgressHooks).Assembly.GetType("Ghcp.TestEgress.TestEgressDetector", false);

        if (detector is null)
        {
            return;
        }

        var finish = detector.GetMethod(
            "FinishSessionAsync",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static
        );

        var drain = detector.GetMethod(
            "DrainViolations",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static
        );

        var gateField = detector.GetField("_finalizeGate", BindingFlags.NonPublic | BindingFlags.Static);

        if (finish is null || drain is null || gateField is null)
        {
            throw new InvalidOperationException("the detector no longer exposes its finalization seam");
        }

        // Hold the finalization self-check at a gate so the activity below starts strictly after the
        // self-check's own awaits and before the report is sealed.
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        gateField.SetValue(
            null,
            new Func<Task>(() =>
            {
                entered.TrySetResult();
                return release.Task;
            })
        );

        var session = (Task)finish.Invoke(null, null)!;
        var reached = await Task.WhenAny(session, entered.Task).ConfigureAwait(false);

        if (!ReferenceEquals(reached, entered.Task))
        {
            throw new InvalidOperationException("the session ended before the self-check gate was reached");
        }

        var duringSelfCheck = StartConnectActivity();
        release.SetResult();

        var pendingFailure = await ExpectedFailure.Capture(() => session).ConfigureAwait(false);
        ExpectedFailure.AssertMessage(pendingFailure, "pending unknown, never completed");

        // A start after the report is sealed is a violation of its own, even though it never stops.
        var afterSeal = StartConnectActivity();
        var sealedFailure = await ExpectedFailure.Capture(() => (Task)finish.Invoke(null, null)!).ConfigureAwait(false);
        ExpectedFailure.AssertMessage(sealedFailure, "pending unknown, never completed (started_after_report)");

        // The carve-out attempt after the report is still flagged by the late-violation guard.
        using var client = new TcpClient();
        using var cancellation = new CancellationTokenSource(Bound);

        var error = await ExpectedFailure
            .Capture(() => client.ConnectAsync(Address, Port, cancellation.Token).AsTask())
            .ConfigureAwait(false);

        ExpectedFailure.AssertConnectFailure(error);
        _ = drain.Invoke(null, [TestIdentity()]);
        GC.KeepAlive(duringSelfCheck);
        GC.KeepAlive(afterSeal);
    }

    private static Activity? StartConnectActivity()
    {
        var previous = Activity.Current;

        using var source = new ActivitySource(EgressClassifier.SocketsSource);

        var activity = source.StartActivity(EgressClassifier.ConnectOperation);

        Activity.Current = previous;
        return activity;
    }

    private static string TestIdentity() =>
        typeof(EarlyFinishCanaryTests).FullName + "." + nameof(EndSessionEarlyCannotHideViolation);
}
