using System.Reflection;

namespace Ghcp.TestEgress.Canary;

/// <summary>
/// Runs an action on a foreground thread once the detector signals the session seal, so the action starts
/// strictly after the seal without a sleep and without depending on filesystem change notifications, which
/// do not fire on every container or CI mount. The signal is the detector's one-shot canary seam, installed
/// here by reflection and invoked right after the report is published; a bounded wait fails closed if the
/// session never ends.
/// </summary>
internal static class ReportSeal
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(30.0);

    public static string MarkerPath(string name) =>
        Path.Combine(TestEgressReportWriter.ReportDirectory(), name + ".txt");

    /// <summary>
    /// Starts a foreground thread that waits for the seal and then runs <paramref name="action"/> inside the
    /// calling test's <see cref="ExecutionContext"/>, so the attempt is attributed to that test. The outcome
    /// lands in <c>&lt;name&gt;.txt</c>, so a case that must not fail can prove the attempt happened.
    /// </summary>
    public static void StartAfterSeal(string name, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        var detector = typeof(TestEgressHooks).Assembly.GetType("Ghcp.TestEgress.TestEgressDetector", false);
        var field = detector?.GetField("_sealedSignal", BindingFlags.NonPublic | BindingFlags.Static);

        if (detector is null || field is null)
        {
            throw new InvalidOperationException("the detector no longer exposes its seal seam");
        }

        var marker = MarkerPath(name);
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = ExecutionContext.Capture();

        field.SetValue(null, new Action(() => signal.TrySetResult()));

        var thread = new Thread(() =>
        {
            try
            {
                if (!signal.Task.Wait(Bound))
                {
                    throw new TimeoutException(
                        "the egress session seal was not signalled within " + Bound.TotalSeconds + " s"
                    );
                }

                if (context is null)
                {
                    action();
                }
                else
                {
                    ExecutionContext.Run(context, static state => ((Action)state!)(), action);
                }

                File.WriteAllText(marker, "ran");
            }
            catch (Exception exception)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
                File.WriteAllText(marker, exception.GetType().Name + ": " + exception.Message);
            }
        })
        {
            IsBackground = false,
        };

        thread.Start();
    }
}
