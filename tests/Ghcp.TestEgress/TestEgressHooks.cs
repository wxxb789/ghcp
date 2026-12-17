using TUnit.Core;

namespace Ghcp.TestEgress;

/// <summary>
/// The TUnit side of the guard. The self-check runs once per session; every test is failed for its own
/// violations through <see cref="AfterTest"/>, which refuses a call made before the test body finished, so
/// a test cannot drain its own violation; the session-end hook applies the pending rule, writes the report
/// and fails every violation the session recorded.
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

    /// <summary>
    /// Ends the session, but only from TUnit's own session hook: the framework runs it with the injected
    /// session context as the ambient one and no test running, while a test body, or any hook running for a
    /// test, still has <see cref="TestContext.Current"/>. Everything else throws before anything is sealed,
    /// so a test cannot end the session early and leave a later attempt outside the report.
    /// </summary>
    [After(HookType.TestSession)]
    public static Task AfterSession(TestSessionContext context)
    {
        if (
            context is null
            || !ReferenceEquals(TestSessionContext.Current, context)
            || TestContext.Current is not null
        )
        {
            throw new InvalidOperationException(
                "the egress session end runs only from TUnit's after-test-session hook, so a test cannot seal the session early"
            );
        }

        return TestEgressDetector.FinishSessionAsync();
    }
}
