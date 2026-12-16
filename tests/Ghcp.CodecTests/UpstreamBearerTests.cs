using Ghcp.Kernel.UpstreamCredentials;

namespace Ghcp.CodecTests;

public sealed class UpstreamBearerTests
{
    [Test]
    public async Task ApiBaseGainsOneTrailingSlash()
    {
        var upstream = new UpstreamBearer(new Uri("http://127.0.0.1:4141"), "token-value", DateTimeOffset.UnixEpoch);

        await Assert.That(upstream.ApiBase.AbsoluteUri).IsEqualTo("http://127.0.0.1:4141/");
        await Assert.That(new Uri(upstream.ApiBase, "chat/completions").AbsoluteUri)
            .IsEqualTo("http://127.0.0.1:4141/chat/completions");
    }

    [Test]
    public async Task ApiBaseWithATrailingSlashKeepsExactlyOne()
    {
        var upstream = new UpstreamBearer(new Uri("http://127.0.0.1:4141/"), "token-value", DateTimeOffset.UnixEpoch);

        await Assert.That(upstream.ApiBase.AbsoluteUri).IsEqualTo("http://127.0.0.1:4141/");
        await Assert.That(new Uri(upstream.ApiBase, "chat/completions").AbsoluteUri)
            .IsEqualTo("http://127.0.0.1:4141/chat/completions");
    }

    [Test]
    public async Task ToStringNeverCarriesTheBearerToken()
    {
        var upstream = new UpstreamBearer(new Uri("http://127.0.0.1:4141/"), "secret-bearer-value", DateTimeOffset.UnixEpoch);

        await Assert.That(upstream.ToString().Contains("secret-bearer-value", StringComparison.Ordinal)).IsFalse();
    }
}
