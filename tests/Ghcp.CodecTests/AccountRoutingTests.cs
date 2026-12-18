using System.Text.Json;
using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.CodecTests;

public sealed class AccountRoutingTests
{
    [Test]
    [Arguments("""{"baseHostname":"a.localhost","defaultAccount":"x","extra":1}""")]
    [Arguments("""{"baseHostname":"a.localhost","defaultAccount":""}""")]
    [Arguments("""{"baseHostname":"a.localhost","defaultAccount":"-x"}""")]
    [Arguments("""{"baseHostname":127,"defaultAccount":"x"}""")]
    [Arguments("""{"baseHostname":"a.localhost","defaultAccount":"x","hostnames":{"a.localhost":"y"}}""")]
    [Arguments("""{"baseHostname":"a.localhost","defaultAccount":"x","hostnames":{"A.localhost":"y","a.localhost.":"z"}}""")]
    [Arguments("""{"baseHostname":"base.localhost","defaultAccount":"x","hostnames":{"A.localhost":"y","a.localhost.":"z"}}""")]
    [Arguments("""{"baseHostname":"127.0.0.1","defaultAccount":"x"}""")]
    [Arguments("""{"baseHostname":"127.1","defaultAccount":"x"}""")]
    [Arguments("""{"baseHostname":"foo.123","defaultAccount":"x"}""")]
    [Arguments("""{"baseHostname":"bad host!","defaultAccount":"x"}""")]
    public async Task InvalidShapesFailNamingTheKey(string routing)
    {
        GhcpConfigurationException? error = await ReadErrorAsync("{\"accountRouting\":" + routing + "}");

        await Assert.That(error).IsNotNull();
        await Assert.That(error!.Message.StartsWith("config.json accountRouting is invalid:", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    [Arguments("café")]
    [Arguments("a٣")]
    [Arguments("a\u212A")]
    [Arguments("aſ")]
    [Arguments("abc\nx")]
    public async Task AccountNamesUseTheAsciiWordClassOfNode(string account)
    {
        string routing = "{\"baseHostname\":\"a.localhost\",\"defaultAccount\":\""
            + JsonEncodedText.Encode(account) + "\"}";
        GhcpConfigurationException? error = await ReadErrorAsync("{\"accountRouting\":" + routing + "}");

        await Assert.That(error).IsNotNull();
        await Assert.That(error!.Message.StartsWith("config.json accountRouting is invalid:", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task A64CharacterLabelIsInvalid()
    {
        string label = new('a', 64);
        GhcpConfigurationException? error = await ReadErrorAsync(
            "{\"accountRouting\":{\"baseHostname\":\"" + label + ".localhost\",\"defaultAccount\":\"x\"}}");

        await Assert.That(error).IsNotNull();
    }

    [Test]
    public async Task ValidRoutingIsNormalized()
    {
        AccountRoutingConfig routing = await ReadRoutingAsync(
            """
            {"accountRouting":{"baseHostname":"A.Example.COM.","defaultAccount":" Work ","hostnames":{"Sub.LocalHost.":"Acct"}}}
            """);

        await Assert.That(routing.BaseHostname).IsEqualTo("a.example.com");
        await Assert.That(routing.DefaultAccount).IsEqualTo("Work");
        await Assert.That(routing.Hostnames.Count).IsEqualTo(1);
        await Assert.That(routing.Hostnames["sub.localhost"]).IsEqualTo("Acct");
    }

    [Test]
    public async Task EveryCorpusRowMatchesOrTakesTheDocumentedAsciiFallback()
    {
        string fixturePath = FixturePaths.Configuration("domain-to-ascii.json");
        using JsonDocument fixture = JsonDocument.Parse(await File.ReadAllTextAsync(fixturePath));
        int rows = 0;

        foreach (JsonElement row in fixture.RootElement.GetProperty("rows").EnumerateArray())
        {
            string input = row.GetProperty("input").GetString()!;
            string expected = row.GetProperty("result").GetString()!;
            rows++;

            bool asciiFallbackInvalid = expected == "invalid"
                || input.Any(c => c >= 0x80)
                || input.Contains('%', StringComparison.Ordinal);

            string baseHostname = "\"" + JsonEncodedText.Encode(input) + "\"";
            GhcpConfigurationException? error = await ReadErrorAsync(
                "{\"accountRouting\":{\"baseHostname\":" + baseHostname + ",\"defaultAccount\":\"x\"}}");

            if (asciiFallbackInvalid)
            {
                await Assert.That(error).IsNotNull();
            }
            else
            {
                await Assert.That(error).IsNull();
                AccountRoutingConfig routing = await ReadRoutingAsync(
                    "{\"accountRouting\":{\"baseHostname\":" + baseHostname + ",\"defaultAccount\":\"x\"}}");
                await Assert.That(routing.BaseHostname).IsEqualTo(expected);
            }
        }

        await Assert.That(rows).IsGreaterThanOrEqualTo(28);
    }

    [Test]
    public async Task PendingHostnamesAreNormalizedForUniquenessAcrossFollowingGoals()
    {
        AccountRoutingConfig routing = await ReadRoutingAsync(
            """{"accountRouting":{"baseHostname":"base.localhost","defaultAccount":"x","hostnames":{"Foo.Localhost":"a","bar.localhost":"b"}}}""");

        await Assert.That(routing.Hostnames.Count).IsEqualTo(2);
        await Assert.That(routing.Hostnames["foo.localhost"]).IsEqualTo("a");
    }

    private static async Task<AccountRoutingConfig> ReadRoutingAsync(string json)
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadWithWarningsAsync(json);
        return file.AccountRouting
            ?? throw new InvalidOperationException(
                "accountRouting missing; present=[" + string.Join(",", file.PresentKeys) + "] warnings=["
                + string.Join(" | ", warnings) + "]");
    }

    private static async Task<GhcpConfigurationException?> ReadErrorAsync(string json)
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

    private static async Task<GhcpConfigFile> ReadAsync(string json)
    {
        (GhcpConfigFile file, _) = await ReadWithWarningsAsync(json);
        return file;
    }

    private static async Task<(GhcpConfigFile File, List<string> Warnings)> ReadWithWarningsAsync(string json)
    {
        using var sandbox = ConfigSandbox.Text(json);
        var warnings = new List<string>();
        GhcpConfigFile file = await new ConfigFileReader(new PlainFileStore())
            .ReadAsync(sandbox.ConfigPath, warnings.Add, CancellationToken.None);
        return (file, warnings);
    }
}
