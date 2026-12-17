using Ghcp.Features.GhcpConfiguration;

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
              "endpoints":["https://df.loki.delve.office.com/api/v1/llmapi/","https://df.loki.delve.office.com/api/v1/llmapi","https://msit.loki.delve.office.com/api/v1/llmapi"]}}
            """);

        await Assert.That(file.M365).IsNotNull();
        await Assert.That(file.M365!.Account).IsEqualTo("work");
        await Assert.That(file.M365.Endpoints!.Count).IsEqualTo(2);
        await Assert.That(file.M365.Endpoints[0].AbsoluteUri).IsEqualTo("https://df.loki.delve.office.com/api/v1/llmapi");
        await Assert.That(file.M365.Extensions.ContainsKey("authBackends")).IsTrue();
    }

    [Test]
    public async Task GheDomainIsKeptForTheCommandRefusal()
    {
        GhcpConfigFile file = await ReadAsync("""{"gheDomain":"x.ghe.com"}""");

        await Assert.That(file.GheDomain).IsEqualTo("x.ghe.com");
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
