using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.CodecTests;

public sealed class ConfigFileReaderTests
{
    [Test]
    public async Task MissingFileGivesDefaultsAndNoWarning()
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(ConfigSandbox.Missing());

        await Assert.That(file.PresentKeys.Count).IsEqualTo(0);
        await Assert.That(warnings.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments("")]
    [Arguments("   ")]
    [Arguments("\n\t\r\n")]
    public async Task EmptyOrWhitespaceFileGivesDefaultsAndNoWarning(string text)
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(ConfigSandbox.Text(text));

        await Assert.That(file.PresentKeys.Count).IsEqualTo(0);
        await Assert.That(warnings.Count).IsEqualTo(0);
    }

    [Test]
    public async Task ByteOrderMarkIsStrippedAndTheFileIsParsedNormally()
    {
        (GhcpConfigFile file, List<string> warnings) =
            await ReadAsync(ConfigSandbox.Text("""{"smallModel":"m"}""", bom: true));

        await Assert.That(file.SmallModel).IsEqualTo("m");
        await Assert.That(warnings.Count).IsEqualTo(0);
    }

    [Test]
    public async Task InvalidUtf8BecomesReplacementCharacters()
    {
        byte[] bytes = [0x7B, 0x22, 0x73, 0x6D, 0x61, 0x6C, 0x6C, 0x4D, 0x6F, 0x64, 0x65, 0x6C, 0x22, 0x3A, 0x22, 0x61, 0xFF, 0x62, 0x22, 0x7D];

        (GhcpConfigFile file, _) = await ReadAsync(new ConfigSandbox(bytes));

        await Assert.That(file.SmallModel).IsEqualTo("a\uFFFDb");
    }

    [Test]
    [Arguments("{\"smallModel\":\"m\" // comment\n    }")]
    [Arguments("""{"smallModel":"m",}""")]
    public async Task CommentOrTrailingCommaTakesTheParseFailurePath(string text)
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(ConfigSandbox.Text(text));

        await Assert.That(file.PresentKeys.Count).IsEqualTo(0);
        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0].StartsWith("Failed to parse config.json:", StringComparison.Ordinal)).IsTrue();
        await Assert.That(warnings[0].EndsWith("Using defaults.", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    [Arguments("[]")]
    [Arguments("null")]
    [Arguments("42")]
    [Arguments("\"text\"")]
    public async Task NonObjectTopLevelGivesTheWarning(string text)
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(ConfigSandbox.Text(text));

        await Assert.That(file.PresentKeys.Count).IsEqualTo(0);
        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0]).IsEqualTo("config.json is not a valid object. Using defaults.");
    }

    [Test]
    public async Task DuplicateKeysKeepTheLastValue()
    {
        (GhcpConfigFile file, _) = await ReadAsync(
            ConfigSandbox.Text("""{"smallModel":"first","smallModel":"last"}"""));

        await Assert.That(file.SmallModel).IsEqualTo("last");
    }

    [Test]
    public async Task Depth1000ParsesAndDepth1100TakesTheParseFailurePath()
    {
        (GhcpConfigFile deepOk, List<string> okWarnings) = await ReadAsync(ConfigSandbox.Text(Nested(1000)));
        await Assert.That(okWarnings.Any(w => w.StartsWith("Failed to parse", StringComparison.Ordinal))).IsFalse();

        (GhcpConfigFile deepFail, List<string> failWarnings) = await ReadAsync(ConfigSandbox.Text(Nested(1100)));
        await Assert.That(deepFail.PresentKeys.Count).IsEqualTo(0);
        await Assert.That(failWarnings.Any(w => w.StartsWith("Failed to parse config.json:", StringComparison.Ordinal))).IsTrue();
        await Assert.That(deepOk).IsNotNull();
    }

    [Test]
    public async Task MalformedAccountRoutingTextFailsNamingTheKey()
    {
        GhcpConfigurationException? error = await CaptureAsync("""{"accountRouting":{,}}""");

        await Assert.That(error!.Message.StartsWith("config.json accountRouting could not be parsed:", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task MalformedM365TextFailsNamingTheKey()
    {
        GhcpConfigurationException? error = await CaptureAsync("""{"m365":{,}}""");

        await Assert.That(error!.Message.StartsWith("config.json m365 could not be parsed:", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task LegacyGitHubTokenIsRemovedWithOneWarningThatNeverPrintsIt()
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(
            ConfigSandbox.Text("""{"githubToken":"gho_SECRET_VALUE","smallModel":"m"}"""));

        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0].Contains("githubToken", StringComparison.Ordinal)).IsTrue();
        await Assert.That(warnings[0].Contains("gho_SECRET_VALUE", StringComparison.Ordinal)).IsFalse();
        await Assert.That(file.SmallModel).IsEqualTo("m");
        await Assert.That(file.PresentKeys.Contains("githubToken")).IsFalse();
    }

    [Test]
    public async Task UnknownKeysGetOneWarningOnlyWhenNothingIsInvalid()
    {
        (_, List<string> unknownOnly) = await ReadAsync(ConfigSandbox.Text("""{"alpha":1,"beta":2}"""));
        await Assert.That(unknownOnly.Count).IsEqualTo(1);
        await Assert.That(unknownOnly[0]).IsEqualTo("config.json contains unknown fields: alpha, beta");

        (_, List<string> withInvalid) = await ReadAsync(ConfigSandbox.Text("""{"alpha":1,"compactUseSmallModel":"no"}"""));
        await Assert.That(withInvalid.Count).IsEqualTo(1);
        await Assert.That(withInvalid[0].Contains("invalid fields", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task ALoneSurrogateInATopLevelKeyIsWarnedAndTheOtherKeysAreKept()
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(
            ConfigSandbox.Text("""{"\uD800":1,"smallModel":"m"}"""));

        await Assert.That(file.SmallModel).IsEqualTo("m");
        await Assert.That(file.PresentKeys.Contains("smallModel")).IsTrue();
        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0]).IsEqualTo("config.json contains a key that is not valid UTF-16; the key is ignored.");
    }

    private static string Nested(int depth)
    {
        var builder = new System.Text.StringBuilder("""{"smallModel":""");
        builder.Append('[');
        for (int i = 1; i < depth; i++)
        {
            builder.Append('[');
        }

        for (int i = 0; i < depth; i++)
        {
            builder.Append(']');
        }

        builder.Append('}');
        return builder.ToString();
    }

    private static async Task<GhcpConfigurationException?> CaptureAsync(string text)
    {
        try
        {
            await ReadAsync(ConfigSandbox.Text(text));
            return null;
        }
        catch (GhcpConfigurationException ex)
        {
            return ex;
        }
    }

    private static async Task<(GhcpConfigFile File, List<string> Warnings)> ReadAsync(ConfigSandbox sandbox)
    {
        using (sandbox)
        {
            var warnings = new List<string>();
            GhcpConfigFile file = await new ConfigFileReader(new PlainFileStore())
                .ReadAsync(sandbox.ConfigPath, warnings.Add, CancellationToken.None);
            return (file, warnings);
        }
    }
}
