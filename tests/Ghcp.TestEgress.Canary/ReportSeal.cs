using System.Globalization;

namespace Ghcp.TestEgress.Canary;

/// <summary>
/// Runs an action on a foreground thread once the detector's report file exists, so the action starts strictly
/// after the session seal without a sleep. The report is the seal's observable; a bounded
/// <see cref="FileSystemWatcher"/> wait fails closed if the session never ends.
/// </summary>
internal static class ReportSeal
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(30.0);

    /// <summary><c>$GHCP_TEST_EGRESS_DIR/&lt;assembly&gt;-&lt;pid&gt;.json</c>, the detector's report.</summary>
    public static string ReportPath() =>
        Path.Combine(
            TestEgressReportWriter.ReportDirectory(),
            typeof(EgressClassifier).Assembly.GetName().Name
                + "-"
                + Environment.ProcessId.ToString(CultureInfo.InvariantCulture)
                + ".json"
        );

    public static string MarkerPath(string name) =>
        Path.Combine(TestEgressReportWriter.ReportDirectory(), name + ".txt");

    /// <summary>
    /// Starts a foreground thread that waits for the report and then runs <paramref name="action"/>; the
    /// outcome lands in <c>&lt;name&gt;.txt</c>, so a case that must not fail can prove the attempt happened.
    /// </summary>
    public static void StartAfterSeal(string name, Action action)
    {
        var report = ReportPath();
        var marker = MarkerPath(name);

        var thread = new Thread(() =>
        {
            try
            {
                WaitForReport(report);
                action();
                File.WriteAllText(marker, "ran");
            }
            catch (Exception exception)
            {
                File.WriteAllText(marker, exception.GetType().Name + ": " + exception.Message);
            }
        })
        {
            IsBackground = false,
        };

        thread.Start();
    }

    private static void WaitForReport(string path)
    {
        var directory = Path.GetDirectoryName(path)!;

        using var watcher = new FileSystemWatcher(directory, Path.GetFileName(path))
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
        };

        watcher.EnableRaisingEvents = true;

        if (File.Exists(path))
        {
            return;
        }

        if (watcher.WaitForChanged(WatcherChangeTypes.Created, Bound).TimedOut)
        {
            throw new TimeoutException("the egress report was not written within " + Bound.TotalSeconds + " s");
        }
    }
}
