using System.Diagnostics;
using System.Reflection;

namespace Ghcp.TestEgress.Canary;

/// <summary>
/// Disposes the detector's listener through reflection. The end-of-session re-check must then fail the
/// run with <c>egress detector blind</c>; without a detector there is no listener and the test passes.
/// </summary>
public sealed class TamperBlindCanaryTests
{
    [Test]
    [Explicit]
    public void ListenerDisposalBlindsSession()
    {
        var detector = typeof(TestEgressHooks).Assembly.GetType("Ghcp.TestEgress.TestEgressDetector", false);
        var field = detector?.GetField("_listener", BindingFlags.NonPublic | BindingFlags.Static);

        (field?.GetValue(null) as ActivityListener)?.Dispose();
    }
}
