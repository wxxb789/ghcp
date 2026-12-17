using System.Diagnostics;
using TUnit.Core;

namespace Ghcp.TestEgress.Canary;

/// <summary>
/// The session hook is public, so a test can await it from its body; it must refuse to seal unless TUnit's
/// own session hook runs it. The refusal leaves the session open, and the connect activity this test starts
/// afterwards is still in the session's in-flight set at the natural end, so it is reported pending and the
/// run fails. No packet is sent, so the case behaves the same on every RID and inside the denied namespace.
/// Without the refusal the manual call writes a clean report first and the attempt lands after the seal,
/// outside that report.
/// </summary>
public sealed class SessionSealCanaryTests
{
    [Test]
    [Explicit]
    public async Task AfterSessionRefusesToSealEarly()
    {
        if (typeof(EgressClassifier).Assembly.GetType("Ghcp.TestEgress.TestEgressDetector", false) is null)
        {
            return;
        }

        try
        {
            await TestEgressHooks.AfterSession(TestSessionContext.Current!);
        }
        catch (InvalidOperationException)
        {
        }

        // A test-owned connect activity that never stops, started after the refused seal: the natural session
        // end still sees it in flight, so the guard reports it pending.
        var previous = Activity.Current;

        using var source = new ActivitySource(EgressClassifier.SocketsSource);
        _ = source.StartActivity(EgressClassifier.ConnectOperation);

        Activity.Current = previous;
    }
}
