using Ghcp.Features.GhcpConfiguration;
using Ghcp.Features.M365BrokerCredential;
using Ghcp.Features.M365Target;

namespace Ghcp.CodecTests;

public sealed class M365ConfigurationTests
{
    [Test]
    [Arguments("\"http://loki.delve.office.com/api/v1/llmapi\"")]
    [Arguments("\"https://evil.test/api/v1/llmapi\"")]
    [Arguments("\"https://u:p@loki.delve.office.com/api/v1/llmapi\"")]
    [Arguments("\"https://loki.delve.office.com/api/v1/llmapi?x=1\"")]
    [Arguments("\"https://loki.delve.office.com/api/v1/llmapi#f\"")]
    [Arguments("\"https://evilmicrosoft.com/api/v1/llmapi\"")]
    [Arguments("\"https://notoffice.com/api/v1/llmapi\"")]
    [Arguments("\"https://xoffice.com/api/v1/llmapi\"")]
    [Arguments("\"https://microsoft.com.evil.test/api/v1/llmapi\"")]
    [Arguments("42")]
    public async Task InvalidEndpointFailsNamingTheKey(string endpoint)
    {
        GhcpConfigurationException? error = await ErrorAsync("{\"m365\":{\"endpoint\":" + endpoint + "}}");

        await Assert.That(error).IsNotNull();
        await Assert.That(error!.Message.StartsWith("config.json m365 is invalid:", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task ValidObjectKeepsUnknownSubKeysAndDeduplicatesEndpoints()
    {
        GhcpConfigFile file = await ReadAsync(
            """
            {"m365":{"account":"work","authBackends":["winrt","msal"],
              "futureKey":{"nested":1},
              "endpoints":["https://df.loki.delve.office.com/api/v1/llmapi/","https://df.loki.delve.office.com/api/v1/llmapi","https://msit.loki.delve.office.com/api/v1/llmapi"]}}
            """);

        await Assert.That(file.M365).IsNotNull();
        await Assert.That(file.M365!.Account).IsEqualTo("work");
        await Assert.That(string.Join(",", file.M365.AuthBackends!)).IsEqualTo("winrt,msal");
        await Assert.That(file.M365.Endpoints!.Count).IsEqualTo(2);
        await Assert.That(file.M365.Endpoints[0].AbsoluteUri).IsEqualTo("https://df.loki.delve.office.com/api/v1/llmapi");
        await Assert.That(file.M365.Extensions.ContainsKey("authBackends")).IsFalse();
        await Assert.That(file.M365.Extensions.ContainsKey("futureKey")).IsTrue();
        IReadOnlyList<string> pending = GhcpConfigKeyRegistry.DescribePendingKeys(file);
        await Assert.That(pending.Any(key => key.StartsWith("m365 ", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task GheDomainIsKeptForTheCommandRefusal()
    {
        GhcpConfigFile file = await ReadAsync("""{"gheDomain":"x.ghe.com"}""");

        await Assert.That(file.GheDomain).IsEqualTo("x.ghe.com");
    }

    [Test, Timeout(10_000)]
    public async Task AuthBackendsDefaults(CancellationToken ct)
    {
        GhcpConfigFile file = await ReadAsync("""{"m365":{"account":"work"}}""");

        await Assert.That(string.Join(",", file.M365!.AuthBackends!)).IsEqualTo("winrt,msal");
    }

    [Test, Timeout(10_000)]
    public async Task KeepConfiguredOrder(CancellationToken ct)
    {
        GhcpConfigFile file = await ReadAsync("""{"m365":{"authBackends":["msal","winrt"]}}""");

        await Assert.That(string.Join(",", file.M365!.AuthBackends!)).IsEqualTo("msal,winrt");
        await Assert.That(file.M365.Extensions.Count).IsEqualTo(0);
    }

    [Test, Timeout(10_000)]
    public async Task RejectUnknownBackend(CancellationToken ct)
    {
        foreach (string bad in new[] { "\"bogus\"", "\"WinRT\"", "\" winrt\"", "\"winrt \"" })
        {
            GhcpConfigurationException? error = await ErrorAsync("{\"m365\":{\"authBackends\":[" + bad + "]}}");
            await Assert.That(error).IsNotNull();
            await Assert.That(error!.Message).IsEqualTo(
                "config.json m365 is invalid: m365.authBackends accepts only winrt and msal, in lowercase and without whitespace.").Because(bad);
        }
    }

    [Test, Timeout(10_000)]
    public async Task RejectDuplicateBackend(CancellationToken ct)
    {
        GhcpConfigurationException? error = await ErrorAsync("""{"m365":{"authBackends":["winrt","winrt"]}}""");

        await Assert.That(error).IsNotNull();
        await Assert.That(error!.Message).IsEqualTo(
            "config.json m365 is invalid: m365.authBackends contains duplicate backend 'winrt'.");
    }

    [Test, Timeout(10_000)]
    public async Task RejectEmptyList(CancellationToken ct)
    {
        GhcpConfigurationException? error = await ErrorAsync("""{"m365":{"authBackends":[]}}""");

        await Assert.That(error).IsNotNull();
        await Assert.That(error!.Message).IsEqualTo("config.json m365 is invalid: m365.authBackends must not be empty");
    }

    [Test, Timeout(10_000)]
    public async Task RejectNonArrayOrNonString(CancellationToken ct)
    {
        GhcpConfigurationException? nonArray = await ErrorAsync("""{"m365":{"authBackends":"winrt"}}""");
        await Assert.That(nonArray).IsNotNull();
        await Assert.That(nonArray!.Message).IsEqualTo(
            "config.json m365 is invalid: expected an array for m365.authBackends");

        GhcpConfigurationException? nonString = await ErrorAsync("""{"m365":{"authBackends":["winrt",42]}}""");
        await Assert.That(nonString).IsNotNull();
        await Assert.That(nonString!.Message).IsEqualTo(
            "config.json m365 is invalid: m365.authBackends entries must be strings");
    }

    [Test, Timeout(10_000)]
    public async Task OptionsBindAccountUpnAndFlagPrecedence(CancellationToken ct)
    {
        GhcpConfigFile file = await ReadAsync(
            """{"m365":{"account":"config-account","upn":"config-upn@example.test","authBackends":["msal","winrt"]}}""");

        M365BrokerOptions configured = M365TargetConfiguration.BrokerOptionsFor(file.M365);
        await Assert.That(string.Join(",", configured.AuthBackends)).IsEqualTo("msal,winrt");
        await Assert.That(configured.Account).IsEqualTo("config-account");
        await Assert.That(configured.Upn).IsEqualTo("config-upn@example.test");
        await Assert.That(configured.MscAuthAccount).IsNull();
        await Assert.That(configured.Selector).IsEqualTo("config-account");
        await Assert.That(configured.UsernameOnly).IsFalse();

        M365BrokerOptions flagged = M365TargetConfiguration.BrokerOptionsFor(file.M365, "flag-account");
        await Assert.That(flagged.MscAuthAccount).IsEqualTo("flag-account");
        await Assert.That(flagged.Selector).IsEqualTo("flag-account");
        await Assert.That(flagged.UsernameOnly).IsFalse();

        var upnOnly = new M365BrokerOptions(["winrt"], Account: null, Upn: "only-upn@example.test");
        await Assert.That(upnOnly.Selector).IsEqualTo("only-upn@example.test");
        await Assert.That(upnOnly.UsernameOnly).IsTrue();
    }

    [Test, Timeout(10_000)]
    public async Task DefaultEndpointIsLoki(CancellationToken ct)
    {
        await Assert.That(M365TargetEndpoints.Default.AbsoluteUri).IsEqualTo("https://loki.delve.office.com/api/v1/llmapi");
        await Assert.That(M365TargetConfiguration.EndpointFor(null)).IsEqualTo(M365TargetEndpoints.Default);
    }

    [Test, Timeout(10_000)]
    public async Task BuiltInsAreTheThreeMicrosoftGateways(CancellationToken ct)
    {
        await Assert.That(string.Join(",", M365TargetEndpoints.BuiltIns.Select(endpoint => endpoint.AbsoluteUri))).IsEqualTo(
            "https://loki.delve.office.com/api/v1/llmapi,"
            + "https://df.loki.delve.office.com/api/v1/llmapi,"
            + "https://msit.loki.delve.office.com/api/v1/llmapi");
    }

    [Test, Timeout(10_000)]
    public async Task ServedEndpointListDeduplicatesBuiltInsSavedAndSelected(CancellationToken ct)
    {
        GhcpConfigFile file = await ReadAsync(
            """
            {"m365":{"endpoint":"https://df.loki.delve.office.com/api/v1/llmapi",
              "endpoints":["https://msit.loki.delve.office.com/api/v1/llmapi","https://df.loki.delve.office.com/api/v1/llmapi","https://agent.office.com/custom"]}}
            """);

        IReadOnlyList<Uri> served = M365TargetEndpoints.Served(file.M365);
        await Assert.That(string.Join(",", served.Select(endpoint => endpoint.AbsoluteUri))).IsEqualTo(
            "https://loki.delve.office.com/api/v1/llmapi,"
            + "https://df.loki.delve.office.com/api/v1/llmapi,"
            + "https://msit.loki.delve.office.com/api/v1/llmapi,"
            + "https://agent.office.com/custom");
        await Assert.That(M365TargetEndpoints.Selected(file.M365).AbsoluteUri)
            .IsEqualTo("https://df.loki.delve.office.com/api/v1/llmapi");
    }

    private static async Task<GhcpConfigFile> ReadAsync(string json)
    {
        using var sandbox = ConfigSandbox.Text(json);
        return await new ConfigFileReader(new PlainFileStore())
            .ReadAsync(sandbox.ConfigPath, _ => { }, CancellationToken.None);
    }

    private static async Task<GhcpConfigurationException?> ErrorAsync(string json)
    {
        try
        {
            await ReadAsync(json);
            return null;
        }
        catch (GhcpConfigurationException ex)
        {
            return ex;
        }
    }
}
