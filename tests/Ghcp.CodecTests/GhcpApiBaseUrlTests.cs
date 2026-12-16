using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.CodecTests;

public sealed class GhcpApiBaseUrlTests
{
    [Test]
    public async Task HttpsBaseIsAcceptedAndNormalized()
    {
        bool ok = GhcpApiBaseUrl.TryCreate("https://api.github.com", out Uri? uri, out string? error);

        await Assert.That(ok).IsTrue();
        await Assert.That(error).IsNull();
        await Assert.That(uri!.AbsoluteUri).IsEqualTo("https://api.github.com/");
    }

    [Test]
    public async Task LoopbackHttpBaseIsAccepted()
    {
        await Assert.That(GhcpApiBaseUrl.TryCreate("http://127.0.0.1:8080", out Uri? ipv4, out _)).IsTrue();
        await Assert.That(ipv4!.AbsoluteUri).IsEqualTo("http://127.0.0.1:8080/");

        await Assert.That(GhcpApiBaseUrl.TryCreate("http://localhost:8080", out Uri? localhost, out _)).IsTrue();
        await Assert.That(localhost!.AbsoluteUri).IsEqualTo("http://localhost:8080/");

        await Assert.That(GhcpApiBaseUrl.TryCreate("http://[::1]:8080", out Uri? ipv6, out _)).IsTrue();
        await Assert.That(ipv6!.AbsoluteUri).IsEqualTo("http://[::1]:8080/");
    }

    [Test]
    public async Task NonLoopbackHttpIsRejected()
    {
        bool ok = GhcpApiBaseUrl.TryCreate("http://api.github.com", out Uri? uri, out string? error);

        await Assert.That(ok).IsFalse();
        await Assert.That(uri).IsNull();
        await Assert.That(error).IsNotNull();
    }

    [Test]
    public async Task UserInfoQueryAndFragmentAreRejected()
    {
        await Assert.That(GhcpApiBaseUrl.TryCreate("https://user:pass@api.github.com", out _, out _)).IsFalse();
        await Assert.That(GhcpApiBaseUrl.TryCreate("https://api.github.com?x=1", out _, out _)).IsFalse();
        await Assert.That(GhcpApiBaseUrl.TryCreate("https://api.github.com#frag", out _, out _)).IsFalse();
    }
}
