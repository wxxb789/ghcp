using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class GhcpConfigResilienceTests
{
    [Test]
    public async Task InvalidBooleanLeavesTheValidSibling(CancellationToken ct)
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
    public async Task NullIsNotAValidOptionalValue(CancellationToken ct)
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
    public async Task IntegralJsonNumbersAreAccepted(string text, int expected, CancellationToken ct)
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(text);

        await Assert.That(file.ResponsesOfficialEmulatorTtlSeconds).IsEqualTo(expected);
        await Assert.That(warnings.Count).IsEqualTo(0);
    }

    [Test]
    [Arguments("""{"upstreamQueueConcurrency":0,"upstreamQueueMaxRetries":2}""", 2)]
    [Arguments("""{"upstreamQueueConcurrency":1e400}""", null)]
    [Arguments("""{"upstreamQueueConcurrency":9007199254740992}""", null)]
    [Arguments("""{"upstreamQueueConcurrency":1.5}""", null)]
    public async Task PositiveIntegerRulesRejectAndKeepSiblings(string text, int? expectedRetries, CancellationToken ct)
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(text);

        await Assert.That(file.UpstreamQueueConcurrency).IsNull();
        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0].Contains("upstreamQueueConcurrency:", StringComparison.Ordinal)).IsTrue();
        await Assert.That(file.UpstreamQueueMaxRetries).IsEqualTo(expectedRetries);
    }

    [Test]
    public async Task EnumValuesAreCaseSensitive(CancellationToken ct)
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(
            """{"modelReasoningEfforts":{"m":"HIGH"},"smallModel":"kept"}""");

        await Assert.That(file.ModelReasoningEfforts).IsNull();
        await Assert.That(file.SmallModel).IsEqualTo("kept");
        await Assert.That(warnings[0].Contains("modelReasoningEfforts:", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task ParameterFiltersNeedAtLeastOneModelAndOneParam(CancellationToken ct)
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(
            """{"responsesApiParameterFilters":[{"models":[],"params":["temperature"]}]}""");

        await Assert.That(file.ResponsesApiParameterFilters).IsNull();
        await Assert.That(warnings[0].Contains("responsesApiParameterFilters", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task AllInvalidKeysGoIntoOneWarningAndValidFieldsAreKept(CancellationToken ct)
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
    public async Task PendingKeysAreListedOnceWithTheirGoals(CancellationToken ct)
    {
        GhcpConfigFile file = (await ReadAsync(
            """{"responsesOfficialEmulator":true,"upstreamQueueConcurrency":1,"m365":{"endpoint":"https://delve.office.com/api"}}""")).File;

        IReadOnlyList<string> pending = GhcpConfigKeyRegistry.DescribePendingKeys(file);

        await Assert.That(pending.SequenceEqual(RegistryPending(file))).IsTrue();
        await Assert.That(pending.Any(static key => key.StartsWith("responsesOfficialEmulator", StringComparison.Ordinal))).IsFalse();
        await Assert.That(pending.Count).IsEqualTo(RegistryPending(file).Count);
    }

    private static IReadOnlyList<string> RegistryPending(GhcpConfigFile file) =>
    [
        .. GhcpConfigKeyRegistry.Keys
            .Where(key => !key.AppliedInThisBuild
                && file.PresentKeys.Contains(key.Name, StringComparer.Ordinal))
            .Select(key => $"{key.Name} ({key.OwnerGoal})"),
    ];

    [Test]
    public async Task EveryRegistryKeyHasAnOwnerAndTheNamesAreUnique(CancellationToken ct)
    {
        await Assert.That(GhcpConfigKeyRegistry.Keys.Count).IsEqualTo(GhcpConfigKeyRegistry.Names.Count);

        foreach (GhcpConfigKey key in GhcpConfigKeyRegistry.Keys)
        {
            await Assert.That(key.OwnerGoal).IsNotEmpty();
            await Assert.That(GhcpConfigKeyRegistry.Find(key.Name)).IsNotNull();
        }
    }

    [Test]
    public async Task ALoneSurrogateInAPendingStringWarnsDefaultsItAndKeepsSiblings(CancellationToken ct)
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(
            """{"smallModel":"\uD800","compactUseSmallModel":true}""");

        await Assert.That(file.SmallModel).IsNull();
        await Assert.That(file.CompactUseSmallModel).IsTrue();
        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0].Contains("smallModel: the string for smallModel is not valid UTF-16", StringComparison.Ordinal)).IsTrue();
        await Assert.That(warnings[0].EndsWith("Using defaults for invalid fields.", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task ALoneSurrogateInAUsedStringWarnsDefaultsTheFieldAndKeepsSiblings(CancellationToken ct)
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(
            """{"modelFallback":{"claudeOpus":"\uD800","claudeSonnet":"fallback"},"smallModel":"kept"}""");

        await Assert.That(file.ModelFallback).IsNull();
        await Assert.That(file.SmallModel).IsEqualTo("kept");
        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0].Contains("modelFallback: the string for claudeOpus is not valid UTF-16", StringComparison.Ordinal)).IsTrue();
        await Assert.That(file.PresentKeys.Contains("modelFallback")).IsFalse();
    }

    [Test]
    [Arguments("""{"overloadFallbacks":{"\uD800":"m"}}""", "overloadFallbacks")]
    [Arguments("""{"modelReasoningEfforts":{"\uD800":"low"}}""", "modelReasoningEfforts")]
    [Arguments("""{"modelFallback":{"claudeOpus":"x","\uD800":1}}""", "modelFallback")]
    [Arguments("""{"responsesApiParameterFilters":[{"models":["m"],"params":["temperature"],"\uD800":1}]}""", "responsesApiParameterFilters")]
    public async Task ALoneSurrogateInAnObjectKeyWarnsAndKeepsSiblings(string text, string key, CancellationToken ct)
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(text);

        await Assert.That(file.PresentKeys.Contains(key)).IsFalse();
        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0].Contains(key + ":", StringComparison.Ordinal)).IsTrue();
        await Assert.That(warnings[0].Contains("not valid UTF-16", StringComparison.Ordinal)).IsTrue();
        await Assert.That(warnings[0].EndsWith("Using defaults for invalid fields.", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    [Arguments("""{"accountRouting":{"baseHostname":"\uD800","defaultAccount":"a"}}""", "config.json accountRouting is invalid: the string for baseHostname is not valid UTF-16")]
    [Arguments("""{"accountRouting":{"\uD800":1}}""", "config.json accountRouting is invalid: unrecognized key that is not valid UTF-16")]
    [Arguments("""{"accountRouting":{"baseHostname":"b.localhost","defaultAccount":"a","hostnames":{"\uD800":"a"}}}""", "config.json accountRouting is invalid: a hostnames key is not valid UTF-16")]
    [Arguments("""{"accountRouting":{"baseHostname":"b.localhost","defaultAccount":"a","hostnames":{"x.localhost":"\uD800"}}}""", "config.json accountRouting is invalid: the string for hostnames.x.localhost is not valid UTF-16")]
    [Arguments("""{"m365":{"endpoint":"\uD800"}}""", "config.json m365 is invalid: the endpoint URL is not valid UTF-16")]
    [Arguments("""{"m365":{"\uD800":1}}""", "config.json m365 is invalid: a key of m365 is not valid UTF-16")]
    [Arguments("""{"githubApiBaseUrl":"\uD800"}""", "config.json githubApiBaseUrl is invalid: the string for githubApiBaseUrl is not valid UTF-16")]
    [Arguments("""{"githubBaseUrl":"\uD800"}""", "config.json githubBaseUrl is invalid: the string for githubBaseUrl is not valid UTF-16")]
    public async Task ALoneSurrogateInARefusedKeyIsTheControlledConfigurationError(string text, string expected, CancellationToken ct)
    {
        using var sandbox = ConfigSandbox.Text(text);
        var warnings = new List<string>();
        GhcpConfigurationException? caught = null;
        try
        {
            await new ConfigFileReader(new PlainFileStore())
                .ReadAsync(sandbox.ConfigPath, warnings.Add, CancellationToken.None);
        }
        catch (GhcpConfigurationException ex)
        {
            caught = ex;
        }

        await Assert.That(caught).IsNotNull();
        await Assert.That(caught!.Message).IsEqualTo(expected);
        await Assert.That(warnings.Count).IsEqualTo(0);
    }

    [Test]
    public async Task EveryTypedKeyRoundTripsIntoItsProperty(CancellationToken ct)
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadAsync(
            """
            {
              "modelFallback":{"claudeOpus":"a","claudeSonnet":"b","claudeHaiku":"c"},
              "smallModel":"small",
              "compactUseSmallModel":true,
              "useFunctionApplyPatch":true,
              "responsesApiAutoCompactInput":true,
              "responsesApiAutoContextManagement":true,
              "responsesApiContextManagementModels":["m"],
              "responsesApiParameterFilters":[{"models":["m"],"params":["temperature"]}],
              "responsesApiParameterFiltersReplaceDefault":true,
              "chatCompletionsUseMaxCompletionTokens":["m"],
              "responsesOfficialEmulator":true,
              "responsesChatCompletionsFallback":true,
              "crossWireReach":true,
              "acceptToolReference":true,
              "responsesOfficialEmulatorTtlSeconds":5,
              "modelReasoningEfforts":{"m":"low"},
              "modelRewrites":[{"from":"a","to":"b"}],
              "upstreamQueueConcurrency":1,
              "upstreamQueueMaxRetries":1,
              "upstreamRecoveryBudgetSeconds":1,
              "overloadFallbacks":{"a":"b"},
              "upstreamQueueBaseDelaySeconds":0,
              "upstreamQueueMaxDelaySeconds":1,
              "gheDomain":"x.ghe.com",
              "m365":{"endpoint":"https://delve.office.com/api"},
              "accountRouting":{"baseHostname":"base.localhost","defaultAccount":"default"},
              "githubApiBaseUrl":"https://api.example.test/",
              "githubBaseUrl":"https://example.test/",
              "editorVersionUrl":"https://editor.example.test/",
              "editorVersionLocalProbe":true,
              "extraCaCertsPath":"/tmp/ca.pem"
            }
            """);

        var missing = new List<string>();
        void Check(string name, object? value)
        {
            if (value is null)
            {
                missing.Add(name);
            }
        }

        Check("modelFallback", file.ModelFallback);
        Check("smallModel", file.SmallModel);
        Check("compactUseSmallModel", file.CompactUseSmallModel);
        Check("useFunctionApplyPatch", file.UseFunctionApplyPatch);
        Check("responsesApiAutoCompactInput", file.ResponsesApiAutoCompactInput);
        Check("responsesApiAutoContextManagement", file.ResponsesApiAutoContextManagement);
        Check("responsesApiContextManagementModels", file.ResponsesApiContextManagementModels);
        Check("responsesApiParameterFilters", file.ResponsesApiParameterFilters);
        Check("responsesApiParameterFiltersReplaceDefault", file.ResponsesApiParameterFiltersReplaceDefault);
        Check("chatCompletionsUseMaxCompletionTokens", file.ChatCompletionsUseMaxCompletionTokens);
        Check("responsesOfficialEmulator", file.ResponsesOfficialEmulator);
        Check("responsesChatCompletionsFallback", file.ResponsesChatCompletionsFallback);
        Check("crossWireReach", file.CrossWireReach);
        Check("acceptToolReference", file.AcceptToolReference);
        Check("responsesOfficialEmulatorTtlSeconds", file.ResponsesOfficialEmulatorTtlSeconds);
        Check("modelReasoningEfforts", file.ModelReasoningEfforts);
        Check("modelRewrites", file.ModelRewrites);
        Check("upstreamQueueConcurrency", file.UpstreamQueueConcurrency);
        Check("upstreamQueueMaxRetries", file.UpstreamQueueMaxRetries);
        Check("upstreamRecoveryBudgetSeconds", file.UpstreamRecoveryBudgetSeconds);
        Check("overloadFallbacks", file.OverloadFallbacks);
        Check("upstreamQueueBaseDelaySeconds", file.UpstreamQueueBaseDelaySeconds);
        Check("upstreamQueueMaxDelaySeconds", file.UpstreamQueueMaxDelaySeconds);
        Check("gheDomain", file.GheDomain);
        Check("m365", file.M365);
        Check("accountRouting", file.AccountRouting);
        Check("githubApiBaseUrl", file.GitHubApiBaseUrl);
        Check("githubBaseUrl", file.GitHubBaseUrl);
        Check("editorVersionUrl", file.EditorVersionUrl);
        Check("editorVersionLocalProbe", file.EditorVersionLocalProbe);

        await Assert.That(string.Join(",", missing)).IsEmpty();
        await Assert.That(warnings.Count).IsEqualTo(0);
        await Assert.That(file.PresentKeys.Count).IsEqualTo(GhcpConfigKeyRegistry.Keys.Count);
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
