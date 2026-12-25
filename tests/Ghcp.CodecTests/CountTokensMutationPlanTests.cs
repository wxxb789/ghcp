using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// The plan `probes/parse-mutation-plan.ts` derives from the goal's test-quality table and the evidence
/// mutation table. Twenty of the 22 entries carry both logs and are `caught`; the two `not run` rows are
/// within the contract's 10% allowance, and each one states its reason in the evidence file.
/// </summary>
public sealed class CountTokensMutationPlanTests
{
    [Test, Timeout(10_000)]
    public async Task PlanMatchesTheCommittedLogs(CancellationToken ct)
    {
        string path = Path.Combine(CountTokensEvidence.Root(), CountTokensEvidence.Probes, "mutation-plan.json");
        await Assert.That(File.Exists(path)).IsTrue().Because("the plan is committed with the evidence");

        using JsonDocument plan = JsonDocument.Parse(await File.ReadAllBytesAsync(path, ct));
        JsonElement entries = plan.RootElement;
        await Assert.That(entries.GetArrayLength()).IsEqualTo(22);

        string mutations = Path.Combine(CountTokensEvidence.Root(), CountTokensEvidence.Mutations);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        int notRun = 0;
        foreach (JsonElement entry in entries.EnumerateArray())
        {
            string id = entry.GetProperty("id").GetString()!;
            string result = entry.GetProperty("result").GetString()!;
            await Assert.That(id.StartsWith("missing-", StringComparison.Ordinal)).IsFalse()
                .Because(entry.GetProperty("entry").GetString()!);
            await Assert.That(ids.Add(id)).IsTrue().Because($"duplicate mutation id {id}");
            await Assert.That(result is "caught" or "not run").IsTrue().Because($"{id}: {result}");
            if (result == "not run")
            {
                notRun++;
                continue;
            }

            foreach (string color in new[] { "red", "green" })
            {
                string[] logs = Directory.GetFiles(mutations, $"{id}.{color}.*");
                await Assert.That(logs.Length).IsEqualTo(1).Because($"{id} {color} log");
            }
        }

        await Assert.That(notRun).IsLessThanOrEqualTo(2).Because("two of 22 rows is the contract's 10% allowance");
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
