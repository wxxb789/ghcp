using System.Reflection;

namespace Ghcp.TestEgress.Canary;

/// <summary>
/// The detector's lifecycle entry points are internal, so a test in another assembly cannot install,
/// self-check, drain or end the session through the supported surface. A public one fails this case.
/// </summary>
public sealed class LifecycleApiCanaryTests
{
    private static readonly string[] LifecycleMethods =
    [
        "Start",
        "SelfCheckAsync",
        "DrainViolations",
        "FinishSessionAsync",
    ];

    [Test]
    [Explicit]
    public async Task LifecycleMethodsAreNotPublic()
    {
        var detector = typeof(TestEgressHooks).Assembly.GetType("Ghcp.TestEgress.TestEgressDetector", false);

        if (detector is null)
        {
            return;
        }

        foreach (var name in LifecycleMethods)
        {
            await Assert.That(detector.GetMethod(name, BindingFlags.Public | BindingFlags.Static)).IsNull();
        }
    }
}
