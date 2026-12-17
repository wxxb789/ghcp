using System.Net;
using Ghcp.Features.GhcpConfiguration;
using EnvProxy = Ghcp.Features.UpstreamProxyFromEnv.UpstreamProxyFromEnv;

namespace Ghcp.CodecTests;

public sealed class Socks5ProxyParseTests
{
    private static readonly Uri Target = new("https://localhost/");

    [Test]
    [Timeout(10_000)]
    [Arguments("socks5://h:1", 1, null, null)]
    [Arguments("SOCKS://h:1", 1, null, null)]
    [Arguments("socks5://h", 1080, null, null)]
    [Arguments("socks5://u:p@h:1", 1, "u", "p")]
    [Arguments("socks5://%75:%70@h:1", 1, "u", "p")]
    [Arguments("socks5://u@h:1", 1, null, null)]
    [Arguments("socks5://:p@h:1", 1, null, null)]
    [Arguments("socks5://u:@h:1", 1, null, null)]
    public async Task NormalizesProxyWithoutExposingUserInfo(string input, int port, string? user, string? password, CancellationToken cancellationToken)
    {
        EnvProxy proxy = Create(input);
        Uri selected = proxy.GetProxy(Target)!;
        await Assert.That(selected.Scheme).IsEqualTo("socks5");
        await Assert.That(selected.Host).IsEqualTo("h");
        await Assert.That(selected.Port).IsEqualTo(port);
        await Assert.That(selected.UserInfo).IsEmpty();
        NetworkCredential? credentials = proxy.Credentials!.GetCredential(selected, "socks5");
        await Assert.That(credentials?.UserName).IsEqualTo(user);
        await Assert.That(credentials?.Password).IsEqualTo(password);
    }

    [Test]
    [Timeout(10_000)]
    [Arguments("socks4://u:p@h:1")]
    [Arguments("socks4a://h:1")]
    [Arguments("socks5h://h:1")]
    public async Task UnsupportedSchemesAreRejectedWithoutUserInfo(string input, CancellationToken cancellationToken)
    {
        GhcpConfigurationException? error = null;
        try { Create(input); }
        catch (GhcpConfigurationException ex) { error = ex; }
        await Assert.That(error?.Message).IsEqualTo("invalid ALL_PROXY: unsupported proxy scheme");
    }

    [Test]
    [Timeout(10_000)]
    [Arguments(true)]
    [Arguments(false)]
    public async Task RejectsDecodedCredentialOver255Bytes(bool username, CancellationToken cancellationToken)
    {
        string longValue = string.Concat(Enumerable.Repeat("%C3%A9", 128));
        string pair = username ? $"{longValue}:p" : $"u:{longValue}";
        GhcpConfigurationException? error = null;
        try { Create($"socks5://{pair}@h"); }
        catch (GhcpConfigurationException ex) { error = ex; }
        await Assert.That(error?.Message).IsEqualTo("invalid ALL_PROXY: SOCKS5 credentials exceed 255 UTF-8 bytes");
    }

    [Test]
    [Timeout(10_000)]
    public async Task AcceptsEncodedFormLongerThan255WhenDecodedFormIs255(CancellationToken cancellationToken)
    {
        EnvProxy proxy = Create($"socks5://{string.Concat(Enumerable.Repeat("%75", 255))}:p@h");
        NetworkCredential? credentials = proxy.Credentials!.GetCredential(proxy.GetProxy(Target)!, "socks5");
        await Assert.That(credentials?.UserName).IsEqualTo(new string('u', 255));
    }

    [Test]
    [Timeout(10_000)]
    public async Task NoProxyBypassesSocks(CancellationToken cancellationToken)
    {
        EnvProxy proxy = Create("socks5://h:1", noProxy: "localhost");
        await Assert.That(proxy.GetProxy(Target)).IsNull();
        await Assert.That(proxy.GetProxy(new Uri("http://127.0.0.1/"))).IsNotNull();
    }

    [Test]
    [Timeout(10_000)]
    public async Task SameProxyAuthorityKeepsCredentialsOfEachVariableSeparate(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var environment = new ConfigPlatformEnvironment();
        environment.Vars["http_proxy"] = "socks5://u:http@127.0.0.1:1080";
        environment.Vars["https_proxy"] = "socks5://127.0.0.1:1080";
        EnvProxy proxy = EnvProxy.Create(environment);
        Uri withCredentials = proxy.GetProxy(new Uri("http://localhost/"))!;
        Uri withoutCredentials = proxy.GetProxy(Target)!;
        await Assert.That(withCredentials.AbsoluteUri).IsEqualTo("socks5://127.0.0.1:1080/");
        await Assert.That(withoutCredentials.AbsoluteUri).IsEqualTo(withCredentials.AbsoluteUri);
        await Assert.That(proxy.Credentials!.GetCredential(withCredentials, "socks5")?.Password).IsEqualTo("http");
        await Assert.That(proxy.Credentials!.GetCredential(withoutCredentials, "socks5")).IsNull();
    }

    private static EnvProxy Create(string value, string? noProxy = null)
    {
        var environment = new ConfigPlatformEnvironment();
        environment.Vars["ALL_PROXY"] = value;
        if (noProxy is not null)
        {
            environment.Vars["NO_PROXY"] = noProxy;
        }

        return EnvProxy.Create(environment);
    }
}
