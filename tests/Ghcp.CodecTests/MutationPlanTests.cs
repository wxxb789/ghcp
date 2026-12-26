using System.Text.Json;
using static Ghcp.CodecTests.TranslationOracleFiles;

namespace Ghcp.CodecTests;

public sealed class MutationPlanTests
{
    [Test, Timeout(10_000)]
    public async Task EveryPlannedMutationHasAnEvidenceDisposition(CancellationToken ct)
    {
        using JsonDocument plan = FixtureJson.ReadDocument(Path.Combine(RepoRoot(), Probes, "mutation-plan.json"));
        await AssertPlan(plan, ct);
    }

    [Test, Timeout(10_000)]
    public async Task EveryCorpusPlannedMutationHasAnEvidenceDisposition(CancellationToken ct)
    {
        using JsonDocument plan = FixtureJson.ReadDocument(Path.Combine(
            RepoRoot(),
            "docs",
            "evidence",
            "0007b-real-request-corpus",
            "probes",
            "mutation-plan.json"));
        await AssertPlan(plan, ct);
        await Assert.That(plan.RootElement.GetArrayLength()).IsEqualTo(34);
    }

    private static async Task AssertPlan(JsonDocument plan, CancellationToken ct)
    {
        _ = ct;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        int notRun = 0;
        foreach (JsonElement row in plan.RootElement.EnumerateArray())
        {
            string entry = row.GetProperty("entry").GetString()!;
            string id = row.GetProperty("id").GetString()!;
            string result = row.GetProperty("result").GetString()!;
            await Assert.That(id).IsNotEmpty().Because(entry);
            await Assert.That(ids.Add(id)).IsTrue().Because(id);
            await Assert.That(result is "caught" or "not run").IsTrue().Because(id);
            if (result == "not run")
            {
                notRun++;
                await Assert.That(row.GetProperty("reason").GetString()).IsNotEmpty().Because(id);
            }
        }

        await Assert.That(ids.Count).IsGreaterThan(0);
        await Assert.That(notRun * 10 <= ids.Count).IsTrue()
            .Because($"{notRun} of {ids.Count} mutations are not run; the contract permits at most 10%.");
    }
}
