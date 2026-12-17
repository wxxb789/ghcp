using System.Net;
using System.Net.Sockets;

namespace Ghcp.TestEgress.Canary;

/// <summary>
/// The control for <see cref="PostSealStartCanaryTests"/>: a loopback connect that starts after the session
/// seal is allowed, so the process must exit 0 and leave a clean report. The marker proves the connect ran
/// after the seal; a detector that failed every post-seal start would turn this case red.
/// </summary>
public sealed class PostSealLoopbackCanaryTests
{
    [Test]
    [Explicit]
    public void LoopbackConnectAfterSealIsAllowed()
    {
        if (typeof(EgressClassifier).Assembly.GetType("Ghcp.TestEgress.TestEgressDetector", false) is null)
        {
            return;
        }

        ReportSeal.StartAfterSeal(
            "post-seal-loopback",
            () =>
            {
                using var server = new TcpListener(IPAddress.Loopback, 0);
                server.Start();
                using var client = new TcpClient();
                client.Connect(IPAddress.Loopback, ((IPEndPoint)server.LocalEndpoint).Port);
                using var accepted = server.AcceptTcpClient();
            }
        );
    }
}
