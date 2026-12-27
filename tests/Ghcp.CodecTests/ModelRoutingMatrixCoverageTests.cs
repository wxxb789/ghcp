using System.Text.Json;
using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.CodecTests;

public sealed class ModelRoutingMatrixCoverageTests
{
    private static async Task<JsonDocument> OracleAsync(CancellationToken ct) =>
        JsonDocument.Parse(await File.ReadAllBytesAsync(
            ModelRoutingEvidence.FilePath(ModelRoutingEvidence.ProbesRoot + "/matrix-rows.oracle.json"),
            ct));

    private static Dictionary<string, string[]> AllocateClasses(JsonElement root)
    {
        var classes = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (JsonElement entry in root.GetProperty("classes").EnumerateArray())
        {
            string name = entry.GetProperty("class").GetString()!;
            string[] composition = entry.GetProperty("composition").EnumerateArray()
                .Select(static item => item.GetString()!)
                .ToArray();
            classes.Add(name, composition);
        }

        return classes;
    }

    private static string[] ExpectedClassesForParityRow(string table, string surface)
    {
        if (table == "Id" && surface == "family-fallback")
        {
            return ["ModelFamilyFallbackScopeTests", "ModelRoutingTraceTests"];
        }

        if (surface.Contains("config.json", StringComparison.Ordinal))
        {
            return ["ModelRoutingConfigTests"];
        }

        if (surface.Contains("MODEL_FALLBACK_CLAUDE_*", StringComparison.Ordinal))
        {
            return ["ModelRoutingConfigTests", "ModelFamilyFallbackScopeTests"];
        }

        if (surface.Contains("modelRewrites", StringComparison.Ordinal)
            && surface.Contains("small-model compact routing", StringComparison.Ordinal))
        {
            return
            [
                "ModelRoutingPolicyParityTests",
                "ModelRewritePolicyTests",
                "CompactModelRoutingTests",
                "ModelRoutingTraceTests",
            ];
        }

        throw new InvalidDataException($"Unmapped 0011a parity row: {table} / {surface}");
    }

    private static string[] ExpectedClassesForBehaviorRow(string key)
    {
        if (key.Contains("modelRewrites", StringComparison.Ordinal))
        {
            return ["ModelRewritePolicyTests", "ModelRoutingPolicyParityTests"];
        }

        if (key.Contains("dash/dot", StringComparison.Ordinal))
        {
            return ["ModelRewritePolicyTests", "ModelRoutingTraceTests"];
        }

        if (key.Contains("modelFallback", StringComparison.Ordinal))
        {
            return
            [
                "ModelFamilyFallbackScopeTests",
                "ModelRoutingConfigTests",
                "ModelRoutingPolicyParityTests",
                "ModelRoutingTraceTests",
            ];
        }

        if (key.Contains("smallModel", StringComparison.Ordinal))
        {
            return
            [
                "CompactModelRoutingTests",
                "ModelRoutingPolicyParityTests",
                "ModelRoutingTraceTests",
            ];
        }

        if (key.Contains("count_tokens", StringComparison.Ordinal))
        {
            return ["CompactModelRoutingTests", "ModelRoutingPolicyParityTests"];
        }

        if (key.Contains("Fallback target", StringComparison.Ordinal))
        {
            return ["ModelFamilyFallbackScopeTests"];
        }

        if (key.Contains("Trace", StringComparison.Ordinal))
        {
            return ["ModelRoutingTraceTests"];
        }

        throw new InvalidDataException($"Unmapped 0011a behavior row: {key}");
    }

    [Test, Timeout(10_000)]
    public async Task ParityMatrixAndConfigKeyRowsMapToTestClasses(CancellationToken ct)
    {
        using JsonDocument oracle = await OracleAsync(ct);
        JsonElement root = oracle.RootElement;
        Dictionary<string, string[]> classes = AllocateClasses(root);
        await Assert.That(classes.Count).IsEqualTo(10);
        await Assert.That(classes.ContainsKey("ModelRoutingPolicyParityTests")).IsTrue();
        await Assert.That(classes.ContainsKey("ModelRoutingConfigTests")).IsTrue();

        JsonElement parityRows = root.GetProperty("parityRows");
        await Assert.That(parityRows.GetArrayLength()).IsGreaterThanOrEqualTo(4);
        var mapped = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement row in parityRows.EnumerateArray())
        {
            string table = row.GetProperty("table").GetString()!;
            string surface = row.GetProperty("surface").GetString()!;
            string[] required = ExpectedClassesForParityRow(table, surface);
            foreach (string name in required)
            {
                await Assert.That(classes.ContainsKey(name)).IsTrue().Because($"{surface} -> {name}");
                mapped.Add(name);
            }
        }

        await Assert.That(mapped.Count).IsGreaterThan(0);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task ConfigKeysOwnedBy0011aAppearInOracleAndAreApplied(CancellationToken ct)
    {
        using JsonDocument oracle = await OracleAsync(ct);
        string[] oracleKeys = oracle.RootElement.GetProperty("configKeys").EnumerateArray()
            .Select(static item => item.GetString()!)
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] registryKeys = GhcpConfigKeyRegistry.Keys
            .Where(static key => key.OwnerGoal == "0011a")
            .Select(static key => key.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();
        await Assert.That(oracleKeys.SequenceEqual(registryKeys)).IsTrue()
            .Because($"oracle [{string.Join(", ", oracleKeys)}] vs registry [{string.Join(", ", registryKeys)}]");
        await Assert.That(registryKeys.Length).IsEqualTo(4);

        foreach (string name in registryKeys)
        {
            GhcpConfigKey key = GhcpConfigKeyRegistry.Find(name)!;
            await Assert.That(key.AppliedInThisBuild).IsTrue().Because(name);
        }

        JsonElement config = ModelRoutingFixture.Read("config.cases.json").GetProperty("cases");
        var configuredKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty fixtureCase in config.EnumerateObject())
        {
            if (fixtureCase.Value.TryGetProperty("config", out JsonElement raw) && raw.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in raw.EnumerateObject())
                {
                    configuredKeys.Add(property.Name);
                }
            }
        }

        foreach (string name in registryKeys)
        {
            await Assert.That(configuredKeys.Contains(name)).IsTrue().Because(name);
        }

        JsonElement defaults = config.GetProperty("defaults").GetProperty("expected");
        await Assert.That(defaults.GetProperty("modelRewrites").GetArrayLength()).IsEqualTo(0);
        await Assert.That(defaults.GetProperty("smallModel").ValueKind).IsEqualTo(JsonValueKind.Null);
        await Assert.That(defaults.GetProperty("compactUseSmallModel").GetBoolean()).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BehaviorTableRowsMapToAtLeastOneClass(CancellationToken ct)
    {
        using JsonDocument oracle = await OracleAsync(ct);
        JsonElement root = oracle.RootElement;
        Dictionary<string, string[]> classes = AllocateClasses(root);
        JsonElement behavior = root.GetProperty("behavior");
        await Assert.That(behavior.GetArrayLength()).IsEqualTo(7);
        foreach (JsonElement row in behavior.EnumerateArray())
        {
            string key = row.GetProperty("key").GetString()!;
            string[] required = ExpectedClassesForBehaviorRow(key);
            await Assert.That(required.Length).IsGreaterThan(0).Because(key);
            foreach (string name in required)
            {
                await Assert.That(classes.ContainsKey(name)).IsTrue().Because($"{key} -> {name}");
            }
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
