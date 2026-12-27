using System.Text.Json;
using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.CodecTests;

public sealed class RequestPolicyConfigTests
{
    private static JsonElement Case(string name) =>
        RequestPolicyFixture.Read("config.cases.json").GetProperty("cases").GetProperty(name);

    private static string ConfigText(JsonElement fixtureCase) =>
        fixtureCase.TryGetProperty("configText", out JsonElement text)
            ? text.GetString()!
            : fixtureCase.GetProperty("config").GetRawText();

    private static async Task<(GhcpConfigFile File, List<string> Warnings)> ReadFileAsync(string configText)
    {
        using var sandbox = ConfigSandbox.Text(configText);
        var warnings = new List<string>();
        GhcpConfigFile file = await new ConfigFileReader(new PlainFileStore())
            .ReadAsync(sandbox.ConfigPath, warnings.Add, CancellationToken.None);
        return (file, warnings);
    }

    private static async Task<(GhcpOptions Options, List<string> Warnings)> ResolveOptionsAsync(string configText)
    {
        using var sandbox = ConfigSandbox.Text(configText);
        var environment = new ConfigPlatformEnvironment();
        var warnings = new List<string>();
        GhcpOptions options = await GhcpOptionsResolver.ResolveAsync(
            new GhcpOptionInputs(),
            environment,
            new PlainFileStore(),
            sandbox.ConfigPath,
            warnings.Add,
            CancellationToken.None);
        return (options, warnings);
    }

    private static string[] Strings(JsonElement array) =>
        [.. array.EnumerateArray().Select(static item => item.GetString()!)];

    [Test, Timeout(10_000)]
    public async Task DefaultsForAllSevenKeys(CancellationToken ct)
    {
        JsonElement fixtureCase = Case("defaults");
        JsonElement expected = fixtureCase.GetProperty("expected");
        (GhcpConfigFile file, List<string> warnings) = await ReadFileAsync(ConfigText(fixtureCase));

        await Assert.That(warnings.Count).IsEqualTo(0);
        await Assert.That(file.AcceptToolReference).IsNull();
        await Assert.That(file.EffectiveAcceptToolReference)
            .IsEqualTo(expected.GetProperty("acceptToolReference").GetBoolean());
        await Assert.That(file.ModelReasoningEfforts).IsNull();
        await Assert.That(file.EffectiveModelReasoningEfforts.Count).IsEqualTo(0);
        await Assert.That(file.ResponsesApiAutoCompactInput).IsNull();
        await Assert.That(file.EffectiveResponsesApiAutoCompactInput)
            .IsEqualTo(expected.GetProperty("responsesApiAutoCompactInput").GetBoolean());
        await Assert.That(file.ResponsesApiAutoContextManagement).IsNull();
        await Assert.That(file.EffectiveResponsesApiAutoContextManagement)
            .IsEqualTo(expected.GetProperty("responsesApiAutoContextManagement").GetBoolean());
        await Assert.That(file.ResponsesApiContextManagementModels).IsNull();
        await Assert.That(file.EffectiveResponsesApiContextManagementModels.Count).IsEqualTo(0);
        await Assert.That(file.ResponsesApiParameterFilters).IsNull();
        await Assert.That(file.EffectiveResponsesApiParameterFilters.Count).IsEqualTo(0);
        await Assert.That(file.ResponsesApiParameterFiltersReplaceDefault).IsNull();
        await Assert.That(file.EffectiveResponsesApiParameterFiltersReplaceDefault)
            .IsEqualTo(expected.GetProperty("responsesApiParameterFiltersReplaceDefault").GetBoolean());
        await Assert.That(GhcpConfigKeyRegistry.DescribePendingKeys(file).Count).IsEqualTo(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AcceptToolReferenceParses(CancellationToken ct)
    {
        JsonElement fixtureCase = Case("accept-tool-reference");
        (GhcpConfigFile file, List<string> warnings) = await ReadFileAsync(ConfigText(fixtureCase));

        await Assert.That(warnings.Count).IsEqualTo(0);
        await Assert.That(file.AcceptToolReference).IsTrue();
        await Assert.That(file.EffectiveAcceptToolReference).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ModelReasoningEffortsValidMap(CancellationToken ct)
    {
        JsonElement fixtureCase = Case("reasoning-efforts-valid");
        (GhcpConfigFile file, List<string> warnings) = await ReadFileAsync(ConfigText(fixtureCase));
        JsonElement expected = fixtureCase.GetProperty("expected").GetProperty("modelReasoningEfforts");

        await Assert.That(warnings.Count).IsEqualTo(0);
        await Assert.That(file.EffectiveModelReasoningEfforts.Count).IsEqualTo(expected.EnumerateObject().Count());
        foreach (JsonProperty property in expected.EnumerateObject())
        {
            await Assert.That(file.EffectiveModelReasoningEfforts[property.Name])
                .IsEqualTo(property.Value.GetString());
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InvalidEffortLevelWarnsAndDefaults(CancellationToken ct)
    {
        JsonElement fixtureCase = Case("reasoning-efforts-invalid");
        JsonElement expected = fixtureCase.GetProperty("expected");
        (GhcpConfigFile file, List<string> warnings) = await ReadFileAsync(ConfigText(fixtureCase));

        await Assert.That(file.ModelReasoningEfforts).IsNull();
        await Assert.That(file.EffectiveModelReasoningEfforts.Count).IsEqualTo(0);
        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0].Contains(expected.GetProperty("warningContains").GetString()!, StringComparison.Ordinal))
            .IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AutoCompactParses(CancellationToken ct)
    {
        JsonElement fixtureCase = Case("auto-compact");
        (GhcpConfigFile file, List<string> warnings) = await ReadFileAsync(ConfigText(fixtureCase));

        await Assert.That(warnings.Count).IsEqualTo(0);
        await Assert.That(file.ResponsesApiAutoCompactInput).IsTrue();
        await Assert.That(file.EffectiveResponsesApiAutoCompactInput).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AutoContextAndModelsParse(CancellationToken ct)
    {
        JsonElement fixtureCase = Case("auto-context-models");
        JsonElement expected = fixtureCase.GetProperty("expected");
        (GhcpConfigFile file, List<string> warnings) = await ReadFileAsync(ConfigText(fixtureCase));

        await Assert.That(warnings.Count).IsEqualTo(0);
        await Assert.That(file.EffectiveResponsesApiAutoContextManagement)
            .IsEqualTo(expected.GetProperty("responsesApiAutoContextManagement").GetBoolean());
        await Assert.That(file.EffectiveResponsesApiContextManagementModels
            .SequenceEqual(Strings(expected.GetProperty("responsesApiContextManagementModels")))).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ParameterFiltersParse(CancellationToken ct)
    {
        JsonElement fixtureCase = Case("parameter-filters");
        JsonElement expected = fixtureCase.GetProperty("expected").GetProperty("responsesApiParameterFilters");
        (GhcpConfigFile file, List<string> warnings) = await ReadFileAsync(ConfigText(fixtureCase));

        await Assert.That(warnings.Count).IsEqualTo(0);
        IReadOnlyList<ResponsesApiParameterFilter> filters = file.EffectiveResponsesApiParameterFilters;
        await Assert.That(filters.Count).IsEqualTo(expected.GetArrayLength());
        for (int index = 0; index < filters.Count; index++)
        {
            await Assert.That(filters[index].Models.SequenceEqual(
                Strings(expected[index].GetProperty("models")))).IsTrue();
            await Assert.That(filters[index].Params.SequenceEqual(
                Strings(expected[index].GetProperty("params")))).IsTrue();
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InvalidParameterFiltersWarnAndDefault(CancellationToken ct)
    {
        JsonElement fixtureCase = Case("parameter-filters-invalid");
        JsonElement expected = fixtureCase.GetProperty("expected");
        (GhcpConfigFile file, List<string> warnings) = await ReadFileAsync(ConfigText(fixtureCase));

        await Assert.That(file.ResponsesApiParameterFilters).IsNull();
        await Assert.That(file.EffectiveResponsesApiParameterFilters.Count).IsEqualTo(0);
        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0].Contains(
            expected.GetProperty("warningContains").GetString()!, StringComparison.Ordinal)).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ReplaceDefaultParses(CancellationToken ct)
    {
        JsonElement fixtureCase = Case("replace-default");
        (GhcpConfigFile file, List<string> warnings) = await ReadFileAsync(ConfigText(fixtureCase));

        await Assert.That(warnings.Count).IsEqualTo(0);
        await Assert.That(file.ResponsesApiParameterFiltersReplaceDefault).IsTrue();
        await Assert.That(file.EffectiveResponsesApiParameterFiltersReplaceDefault).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task AllSevenKeysAppliedNoPendingWarning(CancellationToken ct)
    {
        JsonElement fixtureCase = Case("all-seven-applied");
        JsonElement expected = fixtureCase.GetProperty("expected");
        string configText = ConfigText(fixtureCase);
        (GhcpConfigFile file, List<string> readWarnings) = await ReadFileAsync(configText);
        (_, List<string> optionsWarnings) = await ResolveOptionsAsync(configText);

        await Assert.That(readWarnings.Count).IsEqualTo(0);
        await Assert.That(optionsWarnings.Count).IsEqualTo(0);
        await Assert.That(GhcpConfigKeyRegistry.DescribePendingKeys(file).Count)
            .IsEqualTo(expected.GetProperty("pending").GetArrayLength());
        foreach (string applied in Strings(expected.GetProperty("applied")))
        {
            GhcpConfigKey? key = GhcpConfigKeyRegistry.Find(applied);
            await Assert.That(key).IsNotNull().Because(applied);
            await Assert.That(key!.OwnerGoal).IsEqualTo("0011b").Because(applied);
            await Assert.That(key.AppliedInThisBuild).IsTrue().Because(applied);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
