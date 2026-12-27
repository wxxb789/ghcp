using System.Text.Json;
using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.CodecTests;

public sealed class ModelRoutingConfigTests
{
    private static JsonElement Case(string name) =>
        ModelRoutingFixture.Read("config.cases.json").GetProperty("cases").GetProperty(name);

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

    private static async Task<(GhcpOptions Options, List<string> Warnings)> ResolveOptionsAsync(
        string configText,
        Dictionary<string, string>? environmentVariables = null)
    {
        using var sandbox = ConfigSandbox.Text(configText);
        var environment = new ConfigPlatformEnvironment();
        foreach ((string name, string value) in environmentVariables ?? [])
        {
            environment.Vars[name] = value;
        }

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

    [Test, Timeout(10_000)]
    public async Task DefaultsForThreeKeys(CancellationToken ct)
    {
        JsonElement fixtureCase = Case("defaults");
        (GhcpConfigFile file, List<string> warnings) = await ReadFileAsync(ConfigText(fixtureCase));

        await Assert.That(warnings.Count).IsEqualTo(0);
        await Assert.That(file.ModelRewrites).IsNull();
        await Assert.That(file.EffectiveModelRewrites.Count).IsEqualTo(0);
        await Assert.That(file.EffectiveSmallModel).IsNull();
        await Assert.That(file.EffectiveCompactUseSmallModel).IsFalse();
        await Assert.That(file.CompactUseSmallModel).IsNull();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task EffectiveSmallModelTrimsAndNullsBlank(CancellationToken ct)
    {
        (GhcpConfigFile blank, _) = await ReadFileAsync(ConfigText(Case("blank-small-model")));
        (GhcpConfigFile trimmed, _) = await ReadFileAsync(ConfigText(Case("trimmed-small-model")));

        await Assert.That(blank.EffectiveSmallModel).IsNull();
        await Assert.That(trimmed.EffectiveSmallModel).IsEqualTo("small-x");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ModelRewritesOrderPreserved(CancellationToken ct)
    {
        JsonElement fixtureCase = Case("rewrites-order");
        (GhcpConfigFile file, _) = await ReadFileAsync(ConfigText(fixtureCase));

        ModelRewrite[] actual = file.EffectiveModelRewrites.ToArray();
        JsonElement expected = fixtureCase.GetProperty("expected").GetProperty("modelRewrites");
        await Assert.That(actual.Length).IsEqualTo(expected.GetArrayLength());
        for (int index = 0; index < actual.Length; index++)
        {
            await Assert.That(actual[index].From).IsEqualTo(expected[index].GetProperty("from").GetString());
            await Assert.That(actual[index].To).IsEqualTo(expected[index].GetProperty("to").GetString());
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InvalidModelRewritesWarnsAndDefaults(CancellationToken ct)
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadFileAsync(ConfigText(Case("invalid-rewrites")));

        await Assert.That(file.ModelRewrites).IsNull();
        await Assert.That(file.EffectiveModelRewrites.Count).IsEqualTo(0);
        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0].Contains("modelRewrites", StringComparison.Ordinal)).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InvalidCompactUseSmallModelWarnsAndDefaults(CancellationToken ct)
    {
        (GhcpConfigFile file, List<string> warnings) = await ReadFileAsync(ConfigText(Case("invalid-compact")));

        await Assert.That(file.CompactUseSmallModel).IsNull();
        await Assert.That(file.EffectiveCompactUseSmallModel).IsFalse();
        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0].Contains("compactUseSmallModel", StringComparison.Ordinal)).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task InvalidSurrogateSmallModelWarnsAndDefaults(CancellationToken ct)
    {
        JsonElement fixtureCase = Case("invalid-small-surrogate");
        (GhcpConfigFile file, List<string> warnings) = await ReadFileAsync(ConfigText(fixtureCase));

        await Assert.That(file.SmallModel).IsNull();
        await Assert.That(file.EffectiveSmallModel).IsNull();
        await Assert.That(file.CompactUseSmallModel).IsTrue();
        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0].Contains("smallModel", StringComparison.Ordinal)).IsTrue();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ModelRewritesAppliedNoPendingEntry(CancellationToken ct)
    {
        JsonElement fixtureCase = Case("rewrites-applied");
        string configText = ConfigText(fixtureCase);
        (GhcpConfigFile file, _) = await ReadFileAsync(configText);
        (_, List<string> optionsWarnings) = await ResolveOptionsAsync(configText);

        await Assert.That(file.PresentKeys.Contains("modelRewrites", StringComparer.Ordinal)).IsTrue();
        await Assert.That(GhcpConfigKeyRegistry.DescribePendingKeys(file).Count).IsEqualTo(0);
        await Assert.That(optionsWarnings.Count).IsEqualTo(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ModelFallbackEnvBeatsFileAndDefaultWithCatalog(CancellationToken ct)
    {
        JsonElement precedence = Case("model-fallback-precedence");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonProperty property in precedence.GetProperty("env").EnumerateObject())
        {
            environment[property.Name] = property.Value.GetString()!;
        }

        (GhcpOptions options, _) = await ResolveOptionsAsync(ConfigText(precedence), environment);
        JsonElement expected = precedence.GetProperty("expected");
        foreach ((string property, string sourceProperty) in new[]
                 {
                     ("claudeOpus", "claudeOpusSource"),
                     ("claudeSonnet", "claudeSonnetSource"),
                 })
        {
            Sourced<string?> value = property == "claudeOpus"
                ? options.ModelFallback.ClaudeOpus
                : options.ModelFallback.ClaudeSonnet;
            await Assert.That(value.Value).IsEqualTo(expected.GetProperty(property).GetString());
            await Assert.That(value.Source.ToString()).IsEqualTo(expected.GetProperty(sourceProperty).GetString());
        }

        await Assert.That(options.ModelFallback.ClaudeHaiku.Value).IsNull();
        await Assert.That(options.ModelFallback.ClaudeHaiku.Source).IsEqualTo(GhcpOptionSource.Default);

        JsonElement legacy = Case("legacy-default-with-catalog");
        (GhcpOptions legacyOptions, _) = await ResolveOptionsAsync(ConfigText(legacy));
        var catalog = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement model in legacy.GetProperty("catalog").EnumerateArray())
        {
            catalog.Add(model.GetString()!);
        }

        ModelFallbackValues values = legacyOptions.ModelFallback.Resolve(catalog);
        JsonElement legacyExpected = legacy.GetProperty("expected");
        await Assert.That(values.ClaudeOpus).IsEqualTo(legacyExpected.GetProperty("claudeOpus").GetString());
        await Assert.That(values.ClaudeSonnet).IsEqualTo(legacyExpected.GetProperty("claudeSonnet").GetString());
        await Assert.That(values.ClaudeHaiku).IsEqualTo(legacyExpected.GetProperty("claudeHaiku").GetString());
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task FourRegistryKeysOwned0011aAndApplied(CancellationToken ct)
    {
        string[] keys = ["modelFallback", "smallModel", "compactUseSmallModel", "modelRewrites"];
        foreach (string name in keys)
        {
            GhcpConfigKey? key = GhcpConfigKeyRegistry.Find(name);
            await Assert.That(key).IsNotNull().Because(name);
            await Assert.That(key!.OwnerGoal).IsEqualTo("0011a").Because(name);
            await Assert.That(key.AppliedInThisBuild).IsTrue().Because(name);
        }

        foreach (GhcpConfigKey key in GhcpConfigKeyRegistry.Keys)
        {
            await Assert.That(key.OwnerGoal).IsNotEqualTo("0011").Because(key.Name);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task PendingListAfter0011aNamesOnlySeven0011bKeys(CancellationToken ct)
    {
        JsonElement fixtureCase = Case("all-seven-pending");
        string configText = ConfigText(fixtureCase);
        (GhcpConfigFile file, _) = await ReadFileAsync(configText);
        (_, List<string> warnings) = await ResolveOptionsAsync(configText);
        JsonElement expected = fixtureCase.GetProperty("expected");

        string[] expectedPending = expected.GetProperty("pending").EnumerateArray()
            .Select(static item => item.GetString()!).ToArray();
        IReadOnlyList<string> pending = GhcpConfigKeyRegistry.DescribePendingKeys(file);
        await Assert.That(pending.SequenceEqual(expectedPending)).IsTrue()
            .Because(string.Join(" | ", pending));

        await Assert.That(warnings.Count).IsEqualTo(1);
        await Assert.That(warnings[0]).IsEqualTo(
            "config.json keys not applied yet: " + string.Join(", ", expectedPending));

        foreach (string applied in expected.GetProperty("applied").EnumerateArray().Select(static item => item.GetString()!))
        {
            GhcpConfigKey? key = GhcpConfigKeyRegistry.Find(applied);
            await Assert.That(key).IsNotNull().Because(applied);
            await Assert.That(key!.AppliedInThisBuild).IsTrue().Because(applied);
            await Assert.That(pending.Any(item => item.StartsWith(applied + " (", StringComparison.Ordinal))).IsFalse()
                .Because(applied);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
