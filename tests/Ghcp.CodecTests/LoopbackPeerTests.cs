using System.Net;
using Ghcp.Kernel.LoopbackPeer;

namespace Ghcp.CodecTests;

public sealed class LoopbackPeerTests
{
    [Test]
    [Arguments("127.0.0.1")]
    [Arguments("127.1.2.3")]
    [Arguments("127.255.255.254")]
    [Arguments("::1")]
    [Arguments("::ffff:127.0.0.1")]
    [Arguments("::ffff:127.1.2.3")]
    public async Task LoopbackAddressesAreLoopback(string address)
    {
        await Assert.That(LoopbackPeer.IsLoopback(IPAddress.Parse(address))).IsTrue();
    }

    [Test]
    [Arguments("10.0.0.1")]
    [Arguments("192.168.1.1")]
    [Arguments("0.0.0.0")]
    [Arguments("::")]
    [Arguments("::ffff:10.0.0.1")]
    [Arguments("2001:db8::1")]
    public async Task EverythingElseIsNotLoopback(string address)
    {
        await Assert.That(LoopbackPeer.IsLoopback(IPAddress.Parse(address))).IsFalse();
    }

    [Test]
    public async Task NoAddressIsNotLoopback()
    {
        await Assert.That(LoopbackPeer.IsLoopback(null)).IsFalse();
    }
}
