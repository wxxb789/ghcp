using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// The goal's own Markdown parser emits one id per planned mutation, mapped onto the recorded evidence
/// rows: every entry has a unique id and a result, and the number of unproven entries stays at or below
/// the 10% the contract allows.
/// </summary>
public sealed class NumberHardeningMutationPlanTests
{
    [Test, Timeout(10_000)]
    public async Task EveryPlannedMutationHasARecordedProof(CancellationToken ct)
    {
        using JsonDocument plan = NumberHardeningFiles.Read($"{NumberHardeningFiles.ProbeRoot}/mutation-plan.json");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        int total = 0;
        int notRun = 0;
        foreach (JsonElement entry in plan.RootElement.EnumerateArray())
        {
            total++;
            string id = entry.GetProperty("id").GetString()!;
            await Assert.That(ids.Add(id)).IsTrue().Because($"duplicate mutation id {id}");
            await Assert.That(entry.GetProperty("area").GetString()).IsNotEmpty().Because(id);
            await Assert.That(entry.GetProperty("entry").GetString()).IsNotEmpty().Because(id);
            string result = entry.GetProperty("result").GetString()!;
            await Assert.That(result is "caught" or "not run").IsTrue().Because($"{id}: {result}");
            if (result == "not run")
            {
                notRun++;
            }
        }

        await Assert.That(total).IsEqualTo(17);
        await Assert.That(notRun * 10).IsLessThanOrEqualTo(total);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
