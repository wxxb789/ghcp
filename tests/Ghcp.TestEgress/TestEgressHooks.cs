using TUnit.Core;

namespace Ghcp.TestEgress;

/// <summary>
/// The TUnit side of the guard. The self-check runs once per session; every test is failed for its own
/// violations; the session-end hook applies the pending rule, writes the report and fails whatever was
/// not already attributed to a failed test.
/// </summary>
public static class TestEgressHooks
{
    [Before(HookType.TestSession)]
    public static Task BeforeSession() => TestEgressDetector.SelfCheckAsync();

    [AfterEvery(HookType.Test)]
    public static void AfterTest(TestContext context)
    {
        var violations = TestEgressDetector.DrainViolations(TestEgressDetector.CaptureTest(context));

        if (violations.Count > 0)
        {
            throw new InvalidOperationException(
                string.Join(Environment.NewLine, violations.Select(violation => violation.Describe()))
            );
        }
    }

    [After(HookType.TestSession)]
    public static Task AfterSession() => TestEgressDetector.FinishSessionAsync();
}
