using System.Diagnostics;
using System.Reflection;

namespace Ghcp.TestEgress.Canary;

/// <summary>
/// Ends the session early through reflection and proves the seal window with a gate the finalization
/// self-check awaits: an activity that starts in that window and never stops is reported pending, the first
/// session-end call writes the report and throws it, and test code cannot consume it through the public
/// after-test hook, which refuses a call made before the body finished. The framework hook still throws the
/// violation after this test returns, so the run exits non-zero. Without a detector the test passes.
/// </summary>
public sealed class EarlyFinishCanaryTests
{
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

        var gateField = detector.GetField("_finalizeGate", BindingFlags.NonPublic | BindingFlags.Static);

        if (finish is null || gateField is null)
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

        // The review's bypass: test code calls the public hook from the body to consume its own violation and
        // catches the throw. The hook must refuse instead of draining, so the framework hook still throws the
        // pending violation after this body returns; the harness judges that exit code.
        try
        {
            TestEgressHooks.AfterTest(TestContext.Current!);
        }
        catch (InvalidOperationException)
        {
        }

        GC.KeepAlive(duringSelfCheck);
    }

    private static Activity? StartConnectActivity()
    {
        var previous = Activity.Current;

        using var source = new ActivitySource(EgressClassifier.SocketsSource);

        var activity = source.StartActivity(EgressClassifier.ConnectOperation);

        Activity.Current = previous;
        return activity;
    }
}
