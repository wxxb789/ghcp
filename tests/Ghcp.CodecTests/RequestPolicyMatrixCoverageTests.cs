using System.Text.Json;
using Ghcp.Features.GhcpConfiguration;

namespace Ghcp.CodecTests;

public sealed class RequestPolicyMatrixCoverageTests
{
    private static async Task<JsonDocument> OracleAsync(CancellationToken ct) =>
        JsonDocument.Parse(await File.ReadAllBytesAsync(
            RequestPolicyEvidence.FilePath(RequestPolicyEvidence.ProbesRoot + "/matrix-rows.oracle.json"),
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
        if (surface.StartsWith("Responses request policies", StringComparison.Ordinal))
        {
            return
            [
                "ResponsesCompactionTests",
                "ResponsesContextManagementTests",
                "ResponsesParameterFilterPolicyTests",
                "RequestPolicyParityTests",
            ];
        }

        if (surface.Contains("modelReasoningEfforts", StringComparison.Ordinal)
            && surface.Contains("acceptToolReference", StringComparison.Ordinal))
        {
            return
            [
                "ModelReasoningEffortPolicyTests",
                "AcceptToolReferencePolicyTests",
                "RequestPolicyParityTests",
            ];
        }

        if (surface.Contains("responsesApiAutoCompactInput", StringComparison.Ordinal))
        {
            return ["RequestPolicyConfigTests", "RequestPolicyParityTests"];
        }

        if (surface.Contains("gpt5-shims", StringComparison.Ordinal))
        {
            return ["ResponsesParameterFilterPolicyTests"];
        }

        throw new InvalidDataException($"Unmapped 0011b parity row: {table} / {surface}");
    }

    private static string[] ExpectedClassesForBehaviorRow(string key)
    {
        if (key.Contains("acceptToolReference", StringComparison.Ordinal))
        {
            return ["AcceptToolReferencePolicyTests", "RequestPolicyParityTests"];
        }

        if (key.Contains("modelReasoningEfforts", StringComparison.Ordinal))
        {
            return ["ModelReasoningEffortPolicyTests", "RequestPolicyParityTests"];
        }

        if (key.Contains("responsesApiAutoCompactInput", StringComparison.Ordinal))
        {
            return ["ResponsesCompactionTests", "RequestPolicyParityTests"];
        }

        if (key.Contains("responsesApiAutoContextManagement", StringComparison.Ordinal))
        {
            return ["ResponsesContextManagementTests", "RequestPolicyParityTests"];
        }

        if (key.Contains("responsesApiParameterFilters", StringComparison.Ordinal))
        {
            return ["ResponsesParameterFilterPolicyTests", "RequestPolicyParityTests"];
        }

        if (key.Contains("input_tokens", StringComparison.Ordinal))
        {
            return ["ResponsesParameterFilterPolicyTests"];
        }

        throw new InvalidDataException($"Unmapped 0011b behavior row: {key}");
    }

    [Test, Timeout(10_000)]
    public async Task ParityMatrixAndConfigKeyRowsMapToTestClasses(CancellationToken ct)
    {
        using JsonDocument oracle = await OracleAsync(ct);
        JsonElement root = oracle.RootElement;
        Dictionary<string, string[]> classes = AllocateClasses(root);
        await Assert.That(classes.Count).IsEqualTo(11);
        await Assert.That(classes.ContainsKey("RequestPolicyParityTests")).IsTrue();
        await Assert.That(classes.ContainsKey("RequestPolicyConfigTests")).IsTrue();

        JsonElement parityRows = root.GetProperty("parityRows");
        await Assert.That(parityRows.GetArrayLength()).IsEqualTo(4);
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
    public async Task ConfigKeysOwnedBy0011bAppearInOracleAndAreApplied(CancellationToken ct)
    {
        using JsonDocument oracle = await OracleAsync(ct);
        string[] oracleKeys = oracle.RootElement.GetProperty("configKeys").EnumerateArray()
            .Select(static item => item.GetString()!)
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] registryKeys = GhcpConfigKeyRegistry.Keys
            .Where(static key => key.OwnerGoal == "0011b")
            .Select(static key => key.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();
        await Assert.That(oracleKeys.SequenceEqual(registryKeys)).IsTrue()
            .Because($"oracle [{string.Join(", ", oracleKeys)}] vs registry [{string.Join(", ", registryKeys)}]");
        await Assert.That(registryKeys.Length).IsEqualTo(7);

        foreach (string name in registryKeys)
        {
            GhcpConfigKey key = GhcpConfigKeyRegistry.Find(name)!;
            await Assert.That(key.AppliedInThisBuild).IsTrue().Because(name);
        }

        JsonElement config = RequestPolicyFixture.Read("config.cases.json").GetProperty("cases");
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
        await Assert.That(defaults.GetProperty("acceptToolReference").GetBoolean()).IsFalse();
        await Assert.That(defaults.GetProperty("modelReasoningEfforts").EnumerateObject().Count()).IsEqualTo(0);
        await Assert.That(defaults.GetProperty("responsesApiAutoCompactInput").GetBoolean()).IsFalse();
        await Assert.That(defaults.GetProperty("responsesApiAutoContextManagement").GetBoolean()).IsFalse();
        await Assert.That(defaults.GetProperty("responsesApiContextManagementModels").GetArrayLength()).IsEqualTo(0);
        await Assert.That(defaults.GetProperty("responsesApiParameterFilters").GetArrayLength()).IsEqualTo(0);
        await Assert.That(defaults.GetProperty("responsesApiParameterFiltersReplaceDefault").GetBoolean()).IsFalse();
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task BehaviorTableRowsMapToAtLeastOneClass(CancellationToken ct)
    {
        using JsonDocument oracle = await OracleAsync(ct);
        JsonElement root = oracle.RootElement;
        Dictionary<string, string[]> classes = AllocateClasses(root);
        JsonElement behavior = root.GetProperty("behavior");
        await Assert.That(behavior.GetArrayLength()).IsEqualTo(6);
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
