using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.CodecTests;

public sealed class GhcpConfigResilienceTests
{
    [Test]
    public async Task InvalidBooleanLeavesTheValidSibling()
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(
            """{"compactUseSmallModel":"false","useFunctionApplyPatch":true}""");

        await Assert.That(file.CompactUseSmallModel).IsNull();
        await Assert.That(file.UseFunctionApplyPatch).IsTrue();
        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0].Contains("compactUseSmallModel: expected a boolean", StringComparison.Ordinal)).IsTrue();
        await Assert.That(warnings[0].EndsWith("Using defaults for invalid fields.", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task NullIsNotAValidOptionalValue()
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(
            """{"smallModel":null,"compactUseSmallModel":true}""");

        await Assert.That(file.SmallModel).IsNull();
        await Assert.That(file.CompactUseSmallModel).IsTrue();
        await Assert.That(warnings[0].Contains("smallModel: expected a string", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    [Arguments("""{"responsesOfficialEmulatorTtlSeconds":5.0}""", 5)]
    [Arguments("""{"responsesOfficialEmulatorTtlSeconds":5e0}""", 5)]
    public async Task IntegralJsonNumbersAreAccepted(string text, int expected)
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(text);

        await Assert.That(file.ResponsesOfficialEmulatorTtlSeconds).IsEqualTo(expected);
        await Assert.That(warnings.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments("""{"upstreamQueueConcurrency":0,"upstreamQueueMaxRetries":2}""")]
    [Arguments("""{"upstreamQueueConcurrency":1e400}""")]
    [Arguments("""{"upstreamQueueConcurrency":9007199254740992}""")]
    [Arguments("""{"upstreamQueueConcurrency":1.5}""")]
    public async Task PositiveIntegerRulesRejectAndKeepSiblings(string text)
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(text);

        await Assert.That(file.UpstreamQueueConcurrency).IsNull();
        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0].Contains("upstreamQueueConcurrency:", StringComparison.Ordinal)).IsTrue();
        if (file.UpstreamQueueMaxRetries is int retries)
        {
            await Assert.That(retries).IsEqualTo(2);
        }
    }

    [Test]
    public async Task EnumValuesAreCaseSensitive()
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(
            """{"modelReasoningEfforts":{"m":"HIGH"},"smallModel":"kept"}""");

        await Assert.That(file.ModelReasoningEfforts).IsNull();
        await Assert.That(file.SmallModel).IsEqualTo("kept");
        await Assert.That(warnings[0].Contains("modelReasoningEfforts:", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task ParameterFiltersNeedAtLeastOneModelAndOneParam()
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(
            """{"responsesApiParameterFilters":[{"models":[],"params":["temperature"]}]}""");

        await Assert.That(file.ResponsesApiParameterFilters).IsNull();
        await Assert.That(warnings[0].Contains("responsesApiParameterFilters", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task AllInvalidKeysGoIntoOneWarningAndValidFieldsAreKept()
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(
            """{"compactUseSmallModel":"no","responsesOfficialEmulatorTtlSeconds":0,"smallModel":"ok"}""");

        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0].Contains("compactUseSmallModel:", StringComparison.Ordinal)).IsTrue();
        await Assert.That(warnings[0].Contains("responsesOfficialEmulatorTtlSeconds:", StringComparison.Ordinal)).IsTrue();
        await Assert.That(file.SmallModel).IsEqualTo("ok");
        await Assert.That(file.CompactUseSmallModel).IsNull();
    }

    [Test]
    public async Task PendingKeysAreListedOnceWithTheirGoals()
    {
        GhcpConfigFile file = (await ReadAsync(
            """{"modelRewrites":[],"upstreamQueueConcurrency":1,"responsesApiAutoCompactInput":true}""")).File;

        IReadOnlyList<string> pending = GhcpConfigKeyRegistry.DescribePendingKeys(file);

        await Assert.That(pending.Count).IsEqualTo(3);
        await Assert.That(pending[0]).IsEqualTo("responsesApiAutoCompactInput (0011)");
        await Assert.That(pending[1]).IsEqualTo("modelRewrites (0011)");
        await Assert.That(pending[2]).IsEqualTo("upstreamQueueConcurrency (0012)");
    }

    [Test]
    public async Task EveryRegistryKeyHasAnOwnerAndTheNamesAreUnique()
    {
        await Assert.That(GhcpConfigKeyRegistry.Keys.Count).IsEqualTo(GhcpConfigKeyRegistry.Names.Count);

        foreach (GhcpConfigKey key in GhcpConfigKeyRegistry.Keys)
        {
            await Assert.That(key.OwnerGoal).IsNotEmpty();
            await Assert.That(GhcpConfigKeyRegistry.Find(key.Name)).IsNotNull();
        }
    }

    private static async Task<(GhcpConfigFile File, List<string> Warnings)> ReadAsync(string text)
    {
        using var sandbox = ConfigSandbox.Text(text);
        var warnings = new List<string>();
        GhcpConfigFile file = await new ConfigFileReader(new PlainFileStore())
            .ReadAsync(sandbox.ConfigPath, warnings.Add, CancellationToken.None);
        return (file, warnings);
    }
}
