using System.Net;
using Ghcp.Features.GhcpConfiguration;
using EnvProxy = Ghcp.Features.UpstreamProxyFromEnv.UpstreamProxyFromEnv;

namespace Ghcp.CodecTests;

public sealed class UpstreamProxyFromEnvTests
{
    [Test]
    public async Task LowercaseVariableWinsOverUppercase()
    {
        EnvProxy proxy = Create(("http_proxy", "http://lower:1000"), ("HTTP_PROXY", "http://upper:2000"));

        Uri? selected = proxy.GetProxy(new Uri("http://example.test/"));

        await Assert.That(selected!.Host).IsEqualTo("lower");
    }

    [Test]
    public async Task AllProxyCoversEveryScheme()
    {
        EnvProxy proxy = Create(("all_proxy", "http://all:3128"));

        await Assert.That(proxy.GetProxy(new Uri("http://a.test/"))!.Host).IsEqualTo("all");
        await Assert.That(proxy.GetProxy(new Uri("https://b.test/"))!.Host).IsEqualTo("all");
    }

    [Test]
    public async Task ValueWithoutASchemeGetsTheTargetScheme()
    {
        EnvProxy proxy = Create(("http_proxy", "127.0.0.1:8888"));

        await Assert.That(proxy.GetProxy(new Uri("http://a.test/"))!.Scheme).IsEqualTo("http");

        EnvProxy all = Create(("all_proxy", "127.0.0.1:8888"));
        await Assert.That(all.GetProxy(new Uri("https://a.test/"))!.Scheme).IsEqualTo("https");
        await Assert.That(all.GetProxy(new Uri("https://a.test/"))!.Port).IsEqualTo(8888);
    }

    [Test]
    public async Task EmptyValueCountsAsUnset()
    {
        EnvProxy proxy = Create(("http_proxy", ""), ("all_proxy", "http://all:3128"));

        await Assert.That(proxy.GetProxy(new Uri("http://a.test/"))!.Host).IsEqualTo("all");
    }

    [Test]
    public async Task NoProxyWildcardBypassesEverything()
    {
        EnvProxy proxy = Create(("http_proxy", "http://p:1"), ("no_proxy", "*"));

        await Assert.That(proxy.GetProxy(new Uri("http://a.test/"))).IsNull();
    }

    [Test]
    public async Task DotSuffixIsASuffixMatch()
    {
        EnvProxy proxy = Create(("http_proxy", "http://p:1"), ("no_proxy", ".example.com"));

        await Assert.That(proxy.GetProxy(new Uri("http://foo.example.com/"))).IsNull();
        await Assert.That(proxy.GetProxy(new Uri("http://example.com/"))).IsNotNull();
    }

    [Test]
    public async Task StarSuffixIsASuffixMatchWithoutTheDot()
    {
        EnvProxy proxy = Create(("http_proxy", "http://p:1"), ("no_proxy", "*example.com"));

        await Assert.That(proxy.GetProxy(new Uri("http://badexample.com/"))).IsNull();
    }

    [Test]
    public async Task HostPortEntryMustMatchThePortToo()
    {
        EnvProxy proxy = Create(("http_proxy", "http://p:1"), ("no_proxy", "a.test:8080"));

        await Assert.That(proxy.GetProxy(new Uri("http://a.test:8080/"))).IsNull();
        await Assert.That(proxy.GetProxy(new Uri("http://a.test:9090/"))).IsNotNull();
        await Assert.That(proxy.GetProxy(new Uri("http://a.test/"))).IsNotNull();
    }

    [Test]
    public async Task CommasAndWhitespaceSeparateEntries()
    {
        EnvProxy proxy = Create(("http_proxy", "http://p:1"), ("no_proxy", " a.test ,\tb.test "));

        await Assert.That(proxy.GetProxy(new Uri("http://a.test/"))).IsNull();
        await Assert.That(proxy.GetProxy(new Uri("http://b.test/"))).IsNull();
        await Assert.That(proxy.GetProxy(new Uri("http://c.test/"))).IsNotNull();
    }

    [Test]
    public async Task Ipv6LiteralMatchesWithBrackets()
    {
        EnvProxy proxy = Create(("http_proxy", "http://p:1"), ("no_proxy", "[::1]"));

        await Assert.That(proxy.GetProxy(new Uri("http://[::1]:8080/"))).IsNull();
    }

    [Test]
    public async Task LoopbackHasNoSpecialCase()
    {
        EnvProxy proxy = Create(("http_proxy", "http://p:1"));

        await Assert.That(proxy.GetProxy(new Uri("http://127.0.0.1:8080/"))).IsNotNull();
    }

    [Test]
    [Arguments("socks5://u:p@127.0.0.1:1")]
    [Arguments("socks://u:p@127.0.0.1:1")]
    [Arguments("socks4://u:p@h:1")]
    [Arguments("http://u:p@[::bad")]
    [Arguments("::bad")]
    [Arguments("ftp://h:1")]
    public async Task UnsupportedOrUnparsableValuesFailNamingTheVariable(string value)
    {
        GhcpConfigurationException? error = null;
        try
        {
            Create(("HTTP_PROXY", value));
        }
        catch (GhcpConfigurationException ex)
        {
            error = ex;
        }

        await Assert.That(error).IsNotNull();
        await Assert.That(error!.Message.Contains("HTTP_PROXY", StringComparison.Ordinal)).IsTrue();
        await Assert.That(error.Message.Contains("socks", StringComparison.OrdinalIgnoreCase) || error.Message.Contains("invalid", StringComparison.Ordinal)).IsTrue();
        await Assert.That(error.Message.Contains("u:p", StringComparison.Ordinal)).IsFalse();
        await Assert.That(error.Message.Contains("p@", StringComparison.Ordinal)).IsFalse();
    }

    [Test]
    public async Task UserInfoBecomesProxyCredentialsAndIsNotInTheProxyUrl()
    {
        EnvProxy proxy = Create(("http_proxy", "http://u:p@127.0.0.1:8888"));

        Uri? selected = proxy.GetProxy(new Uri("http://a.test/"));

        await Assert.That(selected!.UserInfo).IsEmpty();
        NetworkCredential? credential = proxy.Credentials!.GetCredential(selected, "Basic");
        await Assert.That(credential!.UserName).IsEqualTo("u");
        await Assert.That(credential.Password).IsEqualTo("p");
    }

    [Test]
    public async Task CredentialsDistinguishTheHttpProxyFromTheHttpsProxyAtTheirDefaultPorts()
    {
        EnvProxy proxy = Create(
            ("HTTP_PROXY", "http://alice:pw@proxy.test"),
            ("HTTPS_PROXY", "https://bob:pw@proxy.test"));

        Uri? httpProxy = proxy.GetProxy(new Uri("http://a.test/"));
        Uri? httpsProxy = proxy.GetProxy(new Uri("https://b.test/"));

        await Assert.That(proxy.Credentials!.GetCredential(httpProxy!, "Basic")!.UserName).IsEqualTo("alice");
        await Assert.That(proxy.Credentials!.GetCredential(httpsProxy!, "Basic")!.UserName).IsEqualTo("bob");
    }

    [Test]
    public async Task CredentialsDistinguishProxiesBySchemeAndPort()
    {
        EnvProxy proxy = Create(
            ("HTTP_PROXY", "http://alice:pw@proxy.test:8080"),
            ("HTTPS_PROXY", "https://bob:pw@proxy.test:8080"));

        Uri? httpProxy = proxy.GetProxy(new Uri("http://a.test/"));
        Uri? httpsProxy = proxy.GetProxy(new Uri("https://b.test/"));

        await Assert.That(proxy.Credentials!.GetCredential(httpProxy!, "Basic")!.UserName).IsEqualTo("alice");
        await Assert.That(proxy.Credentials!.GetCredential(httpsProxy!, "Basic")!.UserName).IsEqualTo("bob");
    }

    [Test]
    public async Task CredentialsDistinguishProxiesOnTwoPortsOfTheSameHost()
    {
        EnvProxy proxy = Create(
            ("HTTP_PROXY", "http://alice:pw@proxy.test:8080"),
            ("ALL_PROXY", "http://bob:pw@proxy.test:8081"));

        Uri? httpProxy = proxy.GetProxy(new Uri("http://a.test/"));
        Uri? httpsProxy = proxy.GetProxy(new Uri("https://b.test/"));

        await Assert.That(proxy.Credentials!.GetCredential(httpProxy!, "Basic")!.UserName).IsEqualTo("alice");
        await Assert.That(proxy.Credentials!.GetCredential(httpsProxy!, "Basic")!.UserName).IsEqualTo("bob");
    }

    private static EnvProxy Create(params (string Name, string Value)[] variables)
    {
        var environment = new ConfigPlatformEnvironment();
        foreach ((string name, string value) in variables)
        {
            environment.Vars[name] = value;
        }

        return EnvProxy.Create(environment);
    }
}
