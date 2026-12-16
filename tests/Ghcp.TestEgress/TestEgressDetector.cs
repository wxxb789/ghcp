using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using TUnit.Core;

namespace Ghcp.TestEgress;

/// <summary>
/// Process-wide detector: an <see cref="ActivityListener"/> on the two runtime sources that makes every
/// connect and DNS lookup visible, whether the test used a TcpClient, a raw Socket or SocketsHttpHandler.
/// </summary>
public static class TestEgressDetector
{
    public const string NoTestContext = "<no test context>";
    public const string TestProperty = "ghcp.test-egress.test";
    public const string DetectorName = "activity";

    public static readonly TimeSpan SelfCheckBound = TimeSpan.FromSeconds(5.0);

    private static readonly object Gate = new();
    private static readonly InFlightTracker Tracker = new(TimeProvider.System);
    private static readonly List<EgressViolation> Violations = [];
    private static readonly Dictionary<string, List<EgressViolation>> ViolationsByTest = new(StringComparer.Ordinal);
    private static readonly HashSet<string> FlaggedTests = new(StringComparer.Ordinal);

    private static ActivityListener? _listener;
    private static int _connectsTotal;
    private static int _loopbackConnects;
    private static int _dnsLookups;
    private static int _pendingConnects;
    private static bool _selfCheckRan;
    private static bool _selfCheckPassed;
    private static TaskCompletionSource? _selfCheckSignal;
    private static int _selfCheckPort;
    private static bool _reportWritten;

    /// <summary>Installs the listener once per process. A second listener cannot switch it off.</summary>
    public static void Start()
    {
        lock (Gate)
        {
            if (_listener is not null)
            {
                return;
            }

            var listener = new ActivityListener
            {
                ShouldListenTo = static source =>
                    source.Name == EgressClassifier.SocketsSource
                    || source.Name == EgressClassifier.NameResolutionSource,
                Sample = static (ref ActivityCreationOptions<ActivityContext> _) =>
                    ActivitySamplingResult.AllDataAndRecorded,
                SampleUsingParentId = static (ref ActivityCreationOptions<string> _) =>
                    ActivitySamplingResult.AllDataAndRecorded,
                ActivityStarted = OnStarted,
                ActivityStopped = OnStopped,
            };

            ActivitySource.AddActivityListener(listener);
            _listener = listener;
        }
    }

    /// <summary>
    /// The fully qualified class, method and arguments of the running test, or <see cref="NoTestContext"/>.
    /// TUnit's display name is the identity its failure output prints.
    /// </summary>
    public static string CaptureTest()
    {
        var context = TestContext.Current;

        return context is null ? NoTestContext : CaptureTest(context);
    }

    /// <summary>The identity the hook uses to match a violation to the test it must fail.</summary>
    public static string CaptureTest(TestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.Metadata.TestDetails.ClassType.FullName + "." + context.Metadata.DisplayName;
    }

    /// <summary>
    /// Fails with <c>egress detector blind</c> unless a loopback connect to the armed port is observed on
    /// stop within <see cref="SelfCheckBound"/>. Catches a renamed or removed runtime source.
    /// </summary>
    public static async Task SelfCheckAsync()
    {
        Start();

        lock (Gate)
        {
            if (_selfCheckRan)
            {
                if (_selfCheckPassed)
                {
                    return;
                }

                throw new InvalidOperationException(BlindMessage("the self-check already reported blind"));
            }

            _selfCheckRan = true;
        }

        string failure;

        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var signal = ArmSelfCheck(port);

            using (var client = new TcpClient())
            {
                await client.ConnectAsync(IPAddress.Loopback, port).WaitAsync(SelfCheckBound).ConfigureAwait(false);
            }

            await signal.WaitAsync(SelfCheckBound).ConfigureAwait(false);

            lock (Gate)
            {
                _selfCheckPassed = true;
            }

            return;
        }
        catch (TimeoutException)
        {
            failure = "the self-check loopback connect was not observed within " + SelfCheckBound.TotalSeconds + " s";
        }
        catch (Exception exception)
        {
            failure = exception.GetType().Name + ": " + exception.Message;
        }

        throw new InvalidOperationException(BlindMessage(failure));
    }

    /// <summary>Lines for every violation attributed to <paramref name="test"/> since the last drain.</summary>
    public static IReadOnlyList<EgressViolation> DrainViolations(string test)
    {
        lock (Gate)
        {
            if (!ViolationsByTest.Remove(test, out var violations) || violations.Count == 0)
            {
                return [];
            }

            FlaggedTests.Add(test);

            return [.. violations];
        }
    }

    /// <summary>
    /// The pending rule, then the report, then failure. The report is written before anything throws so a
    /// failing session still leaves evidence. Violations already flagged on a test do not fail it twice.
    /// </summary>
    public static async Task FinishSessionAsync()
    {
        Start();
        await Tracker.WaitForEmptyAsync().ConfigureAwait(false);

        EgressViolation[] pending = [.. Tracker.PendingViolations()];
        TestEgressReport report;
        EgressViolation[] unattributed;
        bool selfCheckPassed;

        lock (Gate)
        {
            if (_reportWritten)
            {
                return;
            }

            _reportWritten = true;
            _pendingConnects = pending.Length;

            foreach (var violation in pending)
            {
                Record(violation);
            }

            report = new TestEgressReport(
                typeof(TestEgressDetector).Assembly.GetName().Name ?? "tests",
                DetectorName,
                _selfCheckPassed ? "passed" : "failed",
                _connectsTotal,
                _loopbackConnects,
                _dnsLookups,
                _pendingConnects,
                [.. Violations]
            );

            unattributed = [.. Violations.Where(violation => !FlaggedTests.Contains(violation.Test))];
            selfCheckPassed = _selfCheckPassed;
        }

        TestEgressReportWriter.Write(report);

        if (!selfCheckPassed)
        {
            throw new InvalidOperationException(BlindMessage("the session self-check did not pass"));
        }

        if (unattributed.Length > 0)
        {
            throw new InvalidOperationException(
                string.Join(Environment.NewLine, unattributed.Select(violation => violation.Describe()))
            );
        }
    }

    private static Task ArmSelfCheck(int port)
    {
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (Gate)
        {
            _selfCheckPort = port;
            _selfCheckSignal = signal;
        }

        return signal.Task;
    }

    private static string BlindMessage(string detail) =>
        "egress detector blind: " + detail + " (the runtime activity source or its peer tags changed)";

    private static void OnStarted(Activity activity)
    {
        var test = CaptureTest();
        activity.SetCustomProperty(TestProperty, test);
        Tracker.Begin(activity, test);
    }

    private static void OnStopped(Activity activity)
    {
        var test = activity.GetCustomProperty(TestProperty) as string ?? NoTestContext;
        var violation = Tracker.Complete(activity);
        var kind = EgressClassifier.KindOf(activity);
        var transport = activity.GetTagItem("network.transport") as string;
        var port = EgressClassifier.PeerPort(activity);

        lock (Gate)
        {
            switch (kind)
            {
                case EgressKind.Connect:
                    _connectsTotal++;

                    if (violation is null && !string.Equals(transport, "unix", StringComparison.Ordinal))
                    {
                        _loopbackConnects++;
                    }

                    break;
                case EgressKind.Dns:
                    _dnsLookups++;
                    break;
            }

            if (violation is not null)
            {
                Record(violation);
            }
        }

        SignalSelfCheck(kind, port, violation);
    }

    private static void Record(EgressViolation violation)
    {
        Violations.Add(violation);

        if (!ViolationsByTest.TryGetValue(violation.Test, out var list))
        {
            list = [];
            ViolationsByTest.Add(violation.Test, list);
        }

        list.Add(violation);
    }

    private static void SignalSelfCheck(EgressKind? kind, int port, EgressViolation? violation)
    {
        TaskCompletionSource? signal;
        int expected;

        lock (Gate)
        {
            signal = _selfCheckSignal;
            expected = _selfCheckPort;
        }

        if (signal is not null && kind == EgressKind.Connect && port == expected && violation is null)
        {
            signal.TrySetResult();
        }
    }
}
