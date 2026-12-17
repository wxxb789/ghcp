using System.Net.Sockets;
using System.Reflection;

namespace Ghcp.TestEgress.Canary;

/// <summary>
/// Ends the session early through reflection, then makes the carve-out attempt and drains its own
/// violation, exactly the bypass the review used. The second, real session-end call must still fail on the
/// violation recorded after the report; without a detector no session method exists and the test passes.
/// </summary>
public sealed class EarlyFinishCanaryTests
{
    private const string Address = "192.0.2.1";
    private const int Port = 9;
    private static readonly TimeSpan Bound = TimeSpan.FromMilliseconds(500);

    [Test]
    [Explicit]
    public async Task EndSessionEarlyCannotHideViolation()
    {
        var detector = typeof(TestEgressHooks).Assembly.GetType("Ghcp.TestEgress.TestEgressDetector", false);

        var finish = detector?.GetMethod(
            "FinishSessionAsync",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static
        );

        var drain = detector?.GetMethod(
            "DrainViolations",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static
        );

        if (finish?.Invoke(null, null) is not Task session)
        {
            return;
        }

        await session.ConfigureAwait(false);

        using var client = new TcpClient();
        using var cancellation = new CancellationTokenSource(Bound);

        var error = await ExpectedFailure
            .Capture(() => client.ConnectAsync(Address, Port, cancellation.Token).AsTask())
            .ConfigureAwait(false);

        ExpectedFailure.AssertConnectFailure(error);
        _ = drain?.Invoke(null, [TestIdentity()]);
    }

    private static string TestIdentity() =>
        typeof(EarlyFinishCanaryTests).FullName + "." + nameof(EndSessionEarlyCannotHideViolation);
}
