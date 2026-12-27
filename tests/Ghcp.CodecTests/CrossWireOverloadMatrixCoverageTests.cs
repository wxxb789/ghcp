using System.Text;
using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class CrossWireOverloadMatrixCoverageTests
{
    private static async Task<JsonDocument> OracleAsync(CancellationToken ct) =>
        JsonDocument.Parse(await File.ReadAllBytesAsync(
            CrossWireFallbackEvidence.FilePath(CrossWireFallbackEvidence.ProbesRoot + "/matrix-rows.oracle.json"),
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

    private static string MethodName(string compositionItem) =>
        compositionItem.Split([' ', '('], 2, StringSplitOptions.RemoveEmptyEntries)[0];

    private static string[] RequiredClassesForParityRow(string surface)
    {
        if (surface.Contains("Overload model fallback", StringComparison.Ordinal))
        {
            return
            [
                "CrossWireOverloadEligibilityTests",
                "CrossWireOverloadTraceTests",
                "CrossWireOverloadMutationPlanTests",
                "CrossWireOverloadFallbackTests",
            ];
        }

        throw new InvalidDataException($"Unmapped 0011c parity row: {surface}");
    }

    [Test, Timeout(10_000)]
    public async Task ParityRowsAndDeltaRemovalMapToClasses(CancellationToken ct)
    {
        using JsonDocument oracle = await OracleAsync(ct);
        JsonElement root = oracle.RootElement;
        Dictionary<string, string[]> classes = AllocateClasses(root);
        await Assert.That(classes.Count).IsEqualTo(7);
        await Assert.That(classes.ContainsKey("CrossWireOverloadFallbackTests")).IsTrue();

        JsonElement parityRows = root.GetProperty("parityRows");
        await Assert.That(parityRows.GetArrayLength()).IsGreaterThanOrEqualTo(1);
        foreach (JsonElement row in parityRows.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            string surface = row.GetProperty("surface").GetString()!;
            foreach (string required in RequiredClassesForParityRow(surface))
            {
                await Assert.That(classes.ContainsKey(required)).IsTrue().Because($"{surface} -> {required}");
            }
        }

        string deltaRemoval = root.GetProperty("deltaRemoval").GetString()!;
        await Assert.That(deltaRemoval).IsEqualTo(
            string.Join("-", "overload", "fallback", "cross", "wire", "pending"));
        foreach (string required in new[] { "CrossWireOverloadMatrixCoverageTests", "CrossWireOverloadEligibilityTests" })
        {
            await Assert.That(classes.ContainsKey(required)).IsTrue().Because($"delta removal -> {required}");
        }

        string parity = await File.ReadAllTextAsync(
            CrossWireFallbackEvidence.FilePath("docs/design/parity-matrix.md"),
            ct);
        await Assert.That(parity.Contains(deltaRemoval, StringComparison.Ordinal)).IsFalse()
            .Because("the " + deltaRemoval + " delta row must be removed");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task NoCrossWirePendingLiteralRemains(CancellationToken ct)
    {
        string needle = string.Join("-", "cross", "wire", "pending");
        var hits = new List<string>();
        foreach (string rootName in new[] { "src", "tests" })
        {
            string root = CrossWireFallbackEvidence.FilePath(rootName);
            foreach (string path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                string normalized = path.Replace('\\', '/');
                if (normalized.Contains("/bin/", StringComparison.Ordinal)
                    || normalized.Contains("/obj/", StringComparison.Ordinal))
                {
                    continue;
                }

                string text = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(path, ct));
                if (text.Contains(needle, StringComparison.Ordinal))
                {
                    hits.Add(Path.GetRelativePath(CrossWireFallbackEvidence.RepositoryRoot(), path));
                }
            }
        }

        await Assert.That(hits).IsEmpty().Because(string.Join(", ", hits));
    }

    [Test, Timeout(10_000)]
    public async Task FrozenOracleUnchangedAndReachOnRowsHaveEligibilityCases(CancellationToken ct)
    {
        await Assert.That(CrossWireFallbackEvidence.Sha256(
                CrossWireFallbackEvidence.FilePath(CrossWireFallbackEvidence.FrozenOracleRelative)))
            .IsEqualTo(CrossWireFallbackEvidence.FrozenOracleSha);

        using JsonDocument oracle = await OracleAsync(ct);
        Dictionary<string, string[]> classes = AllocateClasses(oracle.RootElement);
        string[] composition = classes["CrossWireOverloadEligibilityTests"];
        await Assert.That(composition.Length).IsEqualTo(10);
        var requiredMethods = new HashSet<string>(
            composition.Select(MethodName),
            StringComparer.Ordinal);

        string fixturePath = Path.Combine(
            FixtureJson.FixtureDirectory("GenerativePipeline"),
            "CrossWireFallback",
            "eligibility-cases.json");
        using JsonDocument fixture = FixtureJson.ReadDocument(fixturePath);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var reachOnTargets = new HashSet<(string Protocol, string Target)>();
        foreach (JsonElement entry in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            string testName = entry.GetProperty("test").GetString()!;
            await Assert.That(requiredMethods.Contains(testName)).IsTrue().Because(testName);
            seen.Add(testName);
            if (entry.GetProperty("reachOn").GetBoolean())
            {
                JsonElement options = entry.GetProperty("options");
                bool reachOff = options.TryGetProperty("disableCrossWireReach", out JsonElement value) && value.GetBoolean();
                await Assert.That(reachOff).IsFalse().Because(entry.GetProperty("name").GetString() ?? testName);
                reachOnTargets.Add((
                    entry.GetProperty("protocol").GetString()!,
                    entry.GetProperty("target").GetString()!));
            }
        }

        foreach (string method in requiredMethods)
        {
            await Assert.That(seen.Contains(method)).IsTrue().Because(method);
        }

        foreach ((string protocol, string target) in new[]
                 {
                     ("messages", "chatOnly"),
                     ("messages", "responsesOnly"),
                     ("messages", "unroutable"),
                     ("responses", "messagesOnly"),
                 })
        {
            await Assert.That(reachOnTargets.Contains((protocol, target))).IsTrue()
                .Because($"{protocol}/{target}");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
