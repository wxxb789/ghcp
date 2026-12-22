using System.Net;
using System.Net.Sockets;

namespace Ghcp.TestEgress.Canary;

/// <summary>
/// A TEST-NET-1 connect that starts after the session seal is a violation; the detector must fail the process
/// at the stop that carries the peer, so the run exits non-zero with the EGRESS line. The attempt comes from a
/// foreground thread that waits for the detector's seal signal, so it is provably after the seal and the
/// process cannot exit before it runs.
/// </summary>
public sealed class PostSealStartCanaryTests
{
    private const string Address = "192.0.2.1";
    private const int Port = 9;
    private static readonly TimeSpan Bound = TimeSpan.FromMilliseconds(500);

    [Test]
    [Explicit]
    public void ConnectAfterSealFailsTheProcess()
    {
        if (typeof(EgressClassifier).Assembly.GetType("Ghcp.TestEgress.TestEgressDetector", false) is null)
        {
            return;
        }

        ReportSeal.StartAfterSeal(
            "post-seal-testnet",
            () =>
            {
                using var client = new TcpClient();
                using var cancellation = new CancellationTokenSource(Bound, TimeProvider.System);

                try
                {
                    client.ConnectAsync(IPAddress.Parse(Address), Port, cancellation.Token)
                        .AsTask()
                        .GetAwaiter()
                        .GetResult();
                }
                catch (SocketException)
                {
                }
                catch (OperationCanceledException)
                {
                }
            }
        );
    }
}
