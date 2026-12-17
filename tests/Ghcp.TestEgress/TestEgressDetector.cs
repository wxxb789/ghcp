using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using TUnit.Core;

namespace Ghcp.TestEgress;

/// <summary>
/// Process-wide detector: an <see cref="ActivityListener"/> on the two runtime sources that makes every
/// connect and DNS lookup visible, whether the test used a TcpClient, a raw Socket or SocketsHttpHandler.
/// </summary>
internal static class TestEgressDetector
{
    internal const string NoTestContext = "<no test context>";
    internal const string TestProperty = "ghcp.test-egress.test";
    internal const string DetectorName = "activity";

    /// <summary>Our own source, so only this listener can answer the probe activity.</summary>
    internal const string ProbeSourceName = "Ghcp.TestEgress.Probe";

    private const string ProbeOperation = ProbeSourceName + ".Check";

    internal static readonly TimeSpan SelfCheckBound = TimeSpan.FromSeconds(5.0);

    private static readonly ActivitySource ProbeSource = new(ProbeSourceName);
    private static readonly object Gate = new();
    private static readonly InFlightTracker Tracker = new(TimeProvider.System);
    private static readonly List<EgressViolation> Violations = [];
    private static readonly Dictionary<string, List<EgressViolation>> ViolationsByTest = new(StringComparer.Ordinal);
    private static readonly HashSet<string> FlaggedTests = new(StringComparer.Ordinal);
    private static readonly List<EgressViolation> LateViolations = [];

    private static ActivityListener? _listener;
    private static int _connectsTotal;
    private static int _loopbackConnects;
    private static int _dnsLookups;
    private static int _pendingConnects;
    private static bool _selfCheckRan;
    private static bool _selfCheckPassed;
    private static string? _selfCheckFailure;
    private static TaskCompletionSource? _selfCheckConnect;
    private static TaskCompletionSource? _selfCheckDns;
    private static TaskCompletionSource? _listenerProbe;
    private static int _selfCheckPort;
    private static bool _reportWritten;

    /// <summary>Installs the listener once per process. A second listener cannot switch it off.</summary>
    internal static void Start()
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
                    || source.Name == EgressClassifier.NameResolutionSource
                    || source.Name == ProbeSourceName,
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
    internal static string CaptureTest()
    {
        var context = TestContext.Current;

        return context is null ? NoTestContext : CaptureTest(context);
    }

    /// <summary>The identity the hook uses to match a violation to the test it must fail.</summary>
    internal static string CaptureTest(TestContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.Metadata.TestDetails.ClassType.FullName + "." + context.Metadata.DisplayName;
    }

    /// <summary>
    /// Fails with <c>egress detector blind</c> unless the listener is registered on the probe source and a
    /// loopback connect to the armed port is observed on stop within <see cref="SelfCheckBound"/>.
    /// </summary>
    internal static async Task SelfCheckAsync()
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

                throw new InvalidOperationException(BlindMessage(_selfCheckFailure ?? "the self-check already reported blind"));
            }

            _selfCheckRan = true;
        }

        var failure = await ObserveAsync(requireDns: false).ConfigureAwait(false);

        if (failure is null)
        {
            lock (Gate)
            {
                _selfCheckPassed = true;
            }

            return;
        }

        lock (Gate)
        {
            _selfCheckFailure = failure;
        }

        throw new InvalidOperationException(BlindMessage(failure));
    }

    /// <summary>Lines for every violation attributed to <paramref name="test"/> since the last drain.</summary>
    internal static IReadOnlyList<EgressViolation> DrainViolations(string test)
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
    /// The pending rule, then a re-check that the listener still observes, then the report, then failure. The
    /// report is written before anything throws so a failing session still leaves evidence. A violation that
    /// arrives after the report is written fails the session from the second call, so ending the session early
    /// cannot hide it.
    /// </summary>
    internal static async Task FinishSessionAsync()
    {
        Start();
        await Tracker.WaitForEmptyAsync().ConfigureAwait(false);

        var pending = Tracker.PendingViolations();
        EgressViolation[] late;

        lock (Gate)
        {
            late = [.. LateViolations];
        }

        if (late.Length > 0)
        {
            throw new InvalidOperationException(
                "egress violations recorded after the report was written:"
                    + Environment.NewLine
                    + string.Join(Environment.NewLine, late.Select(violation => violation.Describe()))
            );
        }

        bool alreadyWritten;

        lock (Gate)
        {
            alreadyWritten = _reportWritten;
        }

        if (alreadyWritten)
        {
            return;
        }

        var failure = await ObserveAsync(requireDns: true).ConfigureAwait(false);
        TestEgressReport report;
        EgressViolation[] unattributed;
        string? blindDetail;

        lock (Gate)
        {
            if (_reportWritten)
            {
                return;
            }

            if (failure is not null)
            {
                _selfCheckPassed = false;
                _selfCheckFailure = failure;
            }

            _pendingConnects = pending.Count;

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
            blindDetail = _selfCheckPassed ? null : _selfCheckFailure;
            _reportWritten = true;
        }

        TestEgressReportWriter.Write(report);

        if (blindDetail is not null)
        {
            throw new InvalidOperationException(BlindMessage(blindDetail));
        }

        if (unattributed.Length > 0)
        {
            throw new InvalidOperationException(
                string.Join(Environment.NewLine, unattributed.Select(violation => violation.Describe()))
            );
        }
    }

    /// <summary>
    /// Arms one self-check and returns null when it is observed, or the reason it was not. The listener
    /// registration is checked first, so a disposed listener fails without waiting for the bound.
    /// </summary>
    private static async Task<string?> ObserveAsync(bool requireDns)
    {
        if (!ListenerProbeObserved())
        {
            return "the activity listener is no longer registered";
        }

        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var connect = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var dns = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            lock (Gate)
            {
                _selfCheckPort = port;
                _selfCheckConnect = connect;
                _selfCheckDns = dns;
            }

            using (var client = new TcpClient())
            {
                await client.ConnectAsync(IPAddress.Loopback, port).WaitAsync(SelfCheckBound).ConfigureAwait(false);
            }

            if (requireDns)
            {
                _ = Dns.GetHostAddresses("localhost");
                await Task.WhenAll(connect.Task, dns.Task).WaitAsync(SelfCheckBound).ConfigureAwait(false);
            }
            else
            {
                await connect.Task.WaitAsync(SelfCheckBound).ConfigureAwait(false);
            }

            return null;
        }
        catch (TimeoutException)
        {
            return "the loopback connect"
                + (requireDns ? " or the localhost lookup was" : " was")
                + " not observed within "
                + SelfCheckBound.TotalSeconds
                + " s";
        }
        catch (Exception exception)
        {
            return exception.GetType().Name + ": " + exception.Message;
        }
    }

    private static string BlindMessage(string detail) =>
        "egress detector blind: " + detail + " (the runtime activity source or its peer tags changed)";

    /// <summary>
    /// Starts a test-owned activity on the probe source and requires this listener's stop callback to see it.
    /// Another listener that samples every source cannot make this pass, and a disposed listener cannot answer.
    /// </summary>
    private static bool ListenerProbeObserved()
    {
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (Gate)
        {
            _listenerProbe = signal;
        }

        try
        {
            var activity = ProbeSource.StartActivity(ProbeOperation);
            activity?.Stop();
            activity?.Dispose();
        }
        finally
        {
            lock (Gate)
            {
                _listenerProbe = null;
            }
        }

        return signal.Task.IsCompleted;
    }

    private static bool IsListenerProbe(Activity activity) =>
        ReferenceEquals(activity.Source, ProbeSource)
        && string.Equals(activity.OperationName, ProbeOperation, StringComparison.Ordinal);

    private static void OnStarted(Activity activity)
    {
        if (IsListenerProbe(activity))
        {
            return;
        }

        var test = CaptureTest();
        activity.SetCustomProperty(TestProperty, test);
        Tracker.Begin(activity, test);
    }

    private static void OnStopped(Activity activity)
    {
        if (IsListenerProbe(activity))
        {
            TaskCompletionSource? probe;

            lock (Gate)
            {
                probe = _listenerProbe;
            }

            probe?.TrySetResult();
            return;
        }

        var test = activity.GetCustomProperty(TestProperty) as string ?? NoTestContext;
        var violation = Tracker.Complete(activity);
        var kind = EgressClassifier.KindOf(activity);
        var transport = activity.GetTagItem("network.transport") as string;
        var name = activity.GetTagItem("dns.question.name") as string;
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

        SignalSelfCheck(kind, port, name);
    }

    private static void Record(EgressViolation violation)
    {
        Violations.Add(violation);

        if (_reportWritten)
        {
            LateViolations.Add(violation);
        }

        if (!ViolationsByTest.TryGetValue(violation.Test, out var list))
        {
            list = [];
            ViolationsByTest.Add(violation.Test, list);
        }

        list.Add(violation);
    }

    private static void SignalSelfCheck(EgressKind? kind, int port, string? name)
    {
        TaskCompletionSource? connect;
        TaskCompletionSource? dns;
        int expected;

        lock (Gate)
        {
            connect = _selfCheckConnect;
            dns = _selfCheckDns;
            expected = _selfCheckPort;
        }

        switch (kind)
        {
            case EgressKind.Connect when connect is not null && port == expected:
                connect.TrySetResult();
                break;
            case EgressKind.Dns when dns is not null && EgressClassifier.IsLoopbackName(name):
                dns.TrySetResult();
                break;
        }
    }
}
