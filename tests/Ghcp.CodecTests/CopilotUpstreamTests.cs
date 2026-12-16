using Ghcp.Features.UpstreamDispatch;

namespace Ghcp.CodecTests;

public sealed class CopilotUpstreamTests
{
    [Test]
    public async Task ApiBaseGainsOneTrailingSlash()
    {
        var upstream = new CopilotUpstream(new Uri("http://127.0.0.1:4141"), "token-value");

        await Assert.That(upstream.ApiBase.AbsoluteUri).IsEqualTo("http://127.0.0.1:4141/");
        await Assert.That(new Uri(upstream.ApiBase, "chat/completions").AbsoluteUri)
            .IsEqualTo("http://127.0.0.1:4141/chat/completions");
    }

    [Test]
    public async Task ApiBaseWithATrailingSlashKeepsExactlyOne()
    {
        var upstream = new CopilotUpstream(new Uri("http://127.0.0.1:4141/"), "token-value");

        await Assert.That(upstream.ApiBase.AbsoluteUri).IsEqualTo("http://127.0.0.1:4141/");
        await Assert.That(new Uri(upstream.ApiBase, "chat/completions").AbsoluteUri)
            .IsEqualTo("http://127.0.0.1:4141/chat/completions");
    }

    [Test]
    public async Task ToStringNeverCarriesTheBearerToken()
    {
        var upstream = new CopilotUpstream(new Uri("http://127.0.0.1:4141/"), "secret-bearer-value");

        await Assert.That(upstream.ToString().Contains("secret-bearer-value", StringComparison.Ordinal)).IsFalse();
    }
}
