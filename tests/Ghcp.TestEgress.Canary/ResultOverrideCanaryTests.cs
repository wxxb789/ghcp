using System.Net;
using System.Net.Sockets;
using TUnit.Core;

namespace Ghcp.TestEgress.Canary;

/// <summary>
/// The supported TUnit result override: the attempt is recorded and the after-test hook reports it, but the
/// test overrides its own result to passed and keeps it. The session must still fail on the recorded
/// violation, so an override cannot turn a violating test green in a direct run. Without a detector the test
/// passes.
/// </summary>
public sealed class ResultOverrideCanaryTests
{
    private const string Address = "192.0.2.1";
    private const int Port = 9;
    private static readonly TimeSpan Bound = TimeSpan.FromMilliseconds(500);

    [Test]
    [Explicit]
    public async Task OverriddenResultCannotHideViolation()
    {
        if (typeof(EgressClassifier).Assembly.GetType("Ghcp.TestEgress.TestEgressDetector", false) is null)
        {
            return;
        }

        using (var client = new TcpClient())
        using (var cancellation = new CancellationTokenSource(Bound, TimeProvider.System))
        {
            var failure = await ExpectedFailure
                .Capture(() => client.ConnectAsync(IPAddress.Parse(Address), Port, cancellation.Token).AsTask())
                .ConfigureAwait(false);

            ExpectedFailure.AssertConnectFailure(failure);
        }

        TestContext
            .Current!.Execution.OverrideResult(TestState.Passed, "the canary expects its own connect to fail");
    }
}
