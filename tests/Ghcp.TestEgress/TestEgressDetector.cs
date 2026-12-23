using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using TUnit.Core;

namespace Ghcp.TestEgress;

/// <summary>
/// Process-wide detector: an <see cref="ActivityListener"/> on the two runtime sources that makes every
/// connect and DNS lookup visible, whether the test used a TcpClient, a raw Socket or SocketsHttpHandler.
/// The report is the pre-seal snapshot; a stop after the seal, and a start after it that never stops, are
/// judged from the activity's own tags and fail the process instead of leaving a clean exit code.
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

    /// <summary>
    /// Set by <see cref="ObserveAsync"/> around the connect and lookup it makes, so the runtime activities it
    /// creates are identified as the detector's own and never enter the in-flight set. Identity, not the
    /// order of the pending snapshot, is what keeps the self-check out of the pending rule.
    /// </summary>
    private static readonly AsyncLocal<bool> SelfCheckScope = new();

    private static ActivityListener? _listener;
    private static int _connectsTotal;
    private static int _loopbackConnects;
    private static int _dnsLookups;
    private static int _pendingConnects;
    private static bool _selfCheckRan;
    private static bool _selfCheckPassed;
    private static string? _selfCheckFailure;
    private static bool _blind;
    private static TaskCompletionSource? _selfCheckConnect;
    private static TaskCompletionSource? _selfCheckDns;
    private static TaskCompletionSource? _listenerProbe;
    private static int _selfCheckPort;
    private static bool _reportWritten;
    private static TestEgressReport? _sealedReport;

    /// <summary>
    /// Canary-only seam: the one-shot gate the canary sets by reflection so the finalization self-check holds
    /// the seal window open deterministically. Nothing in the product reads or sets it.
    /// </summary>
    private static Func<Task>? _finalizeGate;

    /// <summary>
    /// Canary-only seam: the seal's observable. The canary installs it by reflection, and it runs once, right
    /// after the report is published and before the session throws, so a thread can act strictly after the
    /// seal without watching the file: change notifications do not fire on every container or CI mount.
    /// Nothing in the product reads or sets it.
    /// </summary>
    private static Action? _sealedSignal;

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

            // The exit scan is the last chance to judge a post-seal start whose stop never arrives.
            // Registered next to the listener, so it exists exactly once per process.
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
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

                throw BlindFailure(_selfCheckFailure ?? "the self-check already reported blind");
            }

            _selfCheckRan = true;
        }

        var failure = await ObserveAsync(requireDns: false, finalizing: false).ConfigureAwait(false);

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
            throw BlindFailure(failure);
        }
    }

    /// <summary>
    /// Removes and returns the violations attributed to <paramref name="test"/>, for the after-test hook to
    /// report. Only that hook may drain: the call refuses, before touching any state, unless the ambient test
    /// context is this test and its body has finished, so test code cannot consume its own violation to keep
    /// the run green.
    /// </summary>
    internal static IReadOnlyList<EgressViolation> DrainViolations(string test)
    {
        var context = TestContext.Current;

        if (
            context is null
            || !AfterTestBody(context)
            || !string.Equals(CaptureTest(context), test, StringComparison.Ordinal)
        )
        {
            throw new InvalidOperationException(
                "egress violations can only be drained from the after-test hook, after the test body finished"
            );
        }

        lock (Gate)
        {
            if (!ViolationsByTest.Remove(test, out var violations) || violations.Count == 0)
            {
                return [];
            }

            return [.. violations];
        }
    }

    /// <summary>
    /// True once TUnit has a result for the test, which is the after-test hook's phase; in the test body the
    /// result is still null, so a manual hook call from there cannot drain.
    /// </summary>
    private static bool AfterTestBody(TestContext context) => context.Execution.Result is not null;

    /// <summary>
    /// The pending rule, then a re-check that the listener still observes, then the seal, then the report,
    /// then failure. The in-flight set is read inside the lock that seals the report and only after the
    /// awaited re-check, so an activity that starts before the seal is either classified or recorded as
    /// pending; one that stops after the seal is classified in <see cref="OnStopped"/> and fails the
    /// process at once when the policy does not allow it, and one that never stops is caught by
    /// <see cref="ScanSealedInFlight"/> at exit. The report is written before anything throws so a failing
    /// session still leaves evidence, and every recorded violation fails the session, drained or not, so a
    /// test result override cannot turn a violating test green.
    /// </summary>
    internal static async Task FinishSessionAsync()
    {
        Start();
        await Tracker.WaitForEmptyAsync().ConfigureAwait(false);

        bool alreadyWritten;

        lock (Gate)
        {
            alreadyWritten = _reportWritten;
        }

        if (alreadyWritten)
        {
            // Another call sealed the session: judge what is still running before failing on the record.
            ScanSealedInFlight();
            ThrowIfRecorded();
            return;
        }

        var failure = await ObserveAsync(requireDns: true, finalizing: true).ConfigureAwait(false);
        TestEgressReport? report = null;
        EgressViolation[] recorded;
        InvalidOperationException? blindFailure = null;

        lock (Gate)
        {
            // Another call sealed the session while the re-check ran: judge what it left unreported.
            if (!_reportWritten)
            {
                if (failure is not null)
                {
                    _selfCheckPassed = false;
                    _selfCheckFailure = failure;
                }

                // Read the in-flight set here, after the re-check and inside the seal: OnStarted takes the
                // same lock, so every activity that started before this point is either already completed or
                // in this snapshot, and a later stop meets the sealed branch of OnStopped.
                var pending = Tracker.PendingViolations();

                _pendingConnects = pending.Count;

                foreach (var violation in pending)
                {
                    Record(violation);
                }

                if (!_selfCheckPassed && _selfCheckFailure is { } blindDetail)
                {
                    blindFailure = BlindFailure(blindDetail);
                }

                report = new TestEgressReport(
                    typeof(TestEgressDetector).Assembly.GetName().Name ?? "tests",
                    DetectorName,
                    _selfCheckPassed ? "passed" : "failed",
                    _blind,
                    _connectsTotal,
                    _loopbackConnects,
                    _dnsLookups,
                    _pendingConnects,
                    [.. Violations],
                    [],
                    []
                );

                _reportWritten = true;
                _sealedReport = report;
                TestEgressReportWriter.Write(report);
            }

            recorded = Recorded();
        }

        if (report is null)
        {
            ThrowIfRecorded();
            return;
        }

        SignalSealed();

        if (blindFailure is not null)
        {
            throw blindFailure;
        }

        if (recorded.Length > 0)
        {
            throw new InvalidOperationException(RecordedMessage(recorded));
        }
    }

    /// <summary>
    /// Every violation this session recorded, drained or not. Called under <see cref="Gate"/>. A drain only
    /// fails the test that made the attempt, and a test can override its result or run a test-owned
    /// after-hook, so the session judges the record itself instead of trusting the test results.
    /// </summary>
    private static EgressViolation[] Recorded() => [.. Violations];

    private static string RecordedMessage(IEnumerable<EgressViolation> violations) =>
        "egress violations recorded in this session:"
        + Environment.NewLine
        + string.Join(Environment.NewLine, violations.Select(violation => violation.Describe()));

    private static void ThrowIfRecorded()
    {
        EgressViolation[] recorded;

        lock (Gate)
        {
            recorded = Recorded();
        }

        if (recorded.Length > 0)
        {
            throw new InvalidOperationException(RecordedMessage(recorded));
        }
    }

    /// <summary>
    /// Reads the still-running post-seal starts and judges them from their live activity tags: a loopback,
    /// unix or allowed-literal target is ignored, and anything else, including an activity whose target tag
    /// has not landed yet, prints its EGRESS line and fails the process. Runs on
    /// <see cref="AppDomain.ProcessExit"/> and in the sealed session-end branch, wherever still reachable.
    /// </summary>
    private static void ScanSealedInFlight()
    {
        EgressViolation? late = null;

        lock (Gate)
        {
            if (_reportWritten)
            {
                foreach (var entry in Tracker.SealedActivities())
                {
                    late = EgressClassifier.InFlight(entry.Activity, entry.Test, entry.ElapsedMs);

                    if (late is not null)
                    {
                        break;
                    }
                }
            }
        }

        if (late is not null)
        {
            FailAfterSeal(late, neverCompleted: true);
        }
    }

    private static void OnProcessExit(object? sender, EventArgs e) => ScanSealedInFlight();

    /// <summary>Runs the canary's seal observable once, outside the lock that guards it.</summary>
    private static void SignalSealed()
    {
        Action? signal;

        lock (Gate)
        {
            signal = _sealedSignal;
            _sealedSignal = null;
        }

        signal?.Invoke();
    }

    /// <summary>
    /// Arms one self-check and returns null when it is observed, or the reason it was not. The listener
    /// registration is checked first, so a disposed listener fails without waiting for the bound. The
    /// <paramref name="finalizing"/> call also awaits <see cref="_finalizeGate"/> once, after the loopback
    /// connect and the lookup are observed, so the canary can start an activity in the seal window
    /// deterministically.
    /// </summary>
    private static async Task<string?> ObserveAsync(bool requireDns, bool finalizing)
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

            // The connect and the lookup of this block belong to the detector. The marker is read in
            // ActivityStarted, so they are never tracked and the pending rule can never attribute them.
            SelfCheckScope.Value = true;

            try
            {
                using (var client = new TcpClient())
                {
                    await client.ConnectAsync(IPAddress.Loopback, port).WaitAsync(SelfCheckBound, TimeProvider.System).ConfigureAwait(false);
                }

                if (requireDns)
                {
                    _ = Dns.GetHostAddresses("localhost");
                    await Task.WhenAll(connect.Task, dns.Task).WaitAsync(SelfCheckBound, TimeProvider.System).ConfigureAwait(false);
                }
                else
                {
                    await connect.Task.WaitAsync(SelfCheckBound, TimeProvider.System).ConfigureAwait(false);
                }
            }
            finally
            {
                SelfCheckScope.Value = false;
            }

            if (finalizing)
            {
                var gateFailure = await AwaitFinalizeGateAsync().ConfigureAwait(false);

                if (gateFailure is not null)
                {
                    return gateFailure;
                }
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

    /// <summary>
    /// Consumes the one-shot test gate, if the canary installed one, bounded like the self-check so a gate
    /// that is never released fails the session instead of hanging it.
    /// </summary>
    private static async Task<string?> AwaitFinalizeGateAsync()
    {
        Func<Task>? gate;

        lock (Gate)
        {
            gate = _finalizeGate;
            _finalizeGate = null;
        }

        if (gate is null)
        {
            return null;
        }

        try
        {
            await gate().WaitAsync(SelfCheckBound, TimeProvider.System).ConfigureAwait(false);

            return null;
        }
        catch (TimeoutException)
        {
            return "the finalization gate was not released within " + SelfCheckBound.TotalSeconds + " s";
        }
    }

    // Called under Gate, only when reporting blindness.
    private static InvalidOperationException BlindFailure(string detail)
    {
        _blind = true;
        return new InvalidOperationException(
            "egress detector blind: " + detail + " (the runtime activity source or its peer tags changed)"
        );
    }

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

        if (SelfCheckScope.Value)
        {
            return;
        }

        var test = CaptureTest();
        activity.SetCustomProperty(TestProperty, test);

        lock (Gate)
        {
            // A start after the seal is tracked too, flagged: the report is already the pre-seal snapshot and
            // the pending rule never runs again, so this entry exists only for the stop path and the exit
            // scan, which read the tags the runtime sets on the live activity right after this callback.
            Tracker.Begin(activity, test, afterSeal: _reportWritten);
        }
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
        var kind = EgressClassifier.KindOf(activity);
        var transport = activity.GetTagItem("network.transport") as string;
        var name = activity.GetTagItem("dns.question.name") as string;
        var port = EgressClassifier.PeerPort(activity);
        bool afterSeal;

        // Completion, classification and recording are one critical section with the seal, so a stop that
        // races the seal is either in the report or classified below as a post-seal attempt.
        lock (Gate)
        {
            afterSeal = _reportWritten;
            var violation = Tracker.Complete(activity);

            if (!afterSeal)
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
        }

        // The report is sealed, so nothing will read a new record: classify the stopped attempt from its own
        // tags and fail the process when the policy rejects it. A loopback, unix or allowed-literal stop is
        // ignored, so ordinary teardown after the session end cannot produce a false positive.
        if (afterSeal)
        {
            var late = EgressClassifier.Stopped(activity, test, activity.Duration.TotalMilliseconds);

            if (late is not null)
            {
                FailAfterSeal(late, neverCompleted: false);
            }

            return;
        }

        SignalSelfCheck(kind, port, name);
    }

    /// <summary>
    /// The start callback runs before the runtime sets the peer tags, so a post-seal attempt is first
    /// classified at its stop; the exit scan covers the one that never stops. The EGRESS line goes to stderr
    /// first, then the process dies before any later session-end call that the review found could never run.
    /// </summary>
    private static void FailAfterSeal(EgressViolation violation, bool neverCompleted)
    {
        var line = violation.Describe();
        var reason = neverCompleted ? " (after session seal, never completed)" : " (after session seal)";

        lock (Gate)
        {
            // TUnit can redirect Console.Error into a test result that will never be published.
            using (var stderr = new StreamWriter(Console.OpenStandardError()))
            {
                stderr.WriteLine(line);
            }

            if (_sealedReport is { } report)
            {
                var updated = report with
                {
                    SealViolations =
                    [
                        .. report.SealViolations,
                        new TestEgressSealViolation(
                            violation.Test,
                            violation.Address ?? violation.Name ?? "",
                            !neverCompleted
                        ),
                    ],
                    Printed = [.. report.Printed, line],
                };
                _sealedReport = updated;
                TestEgressReportWriter.Write(updated);
            }

            Environment.FailFast(line + reason);
        }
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
