using System.Net;
using System.Net.Sockets;

namespace Ghcp.TestEgress.Canary;

/// <summary>
/// A PTR query for a TEST-NET-1 literal leaves the box, so this case runs only in denied mode (inside the
/// network namespace). Without a network the reverse lookup fails with a SocketException.
/// </summary>
public sealed class ReverseDnsCanaryTests
{
    [Test]
    [Explicit]
    public async Task ReverseLookupFails()
    {
        var error = await ExpectedFailure.Capture(() => Task.Run(() => Dns.GetHostEntry(IPAddress.Parse("192.0.2.1"))));

        if (error is null)
        {
            throw new InvalidOperationException("the reverse lookup unexpectedly succeeded");
        }

        ExpectedFailure.AssertDnsFailure(error);
    }
}
