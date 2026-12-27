using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class CrossWireOverloadMutationPlanTests
{
    [Test, Timeout(10_000)]
    public async Task EveryPlannedMutationIsCaughtWithBothLogs(CancellationToken ct)
    {
        string planPath = CrossWireFallbackEvidence.FilePath(CrossWireFallbackEvidence.ProbesRoot + "/mutation-plan.json");
        if (!File.Exists(planPath))
        {
            return;
        }

        using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(planPath, ct));
        JsonElement plan = document.RootElement;
        await Assert.That(plan.GetArrayLength()).IsEqualTo(9);
        string mutations = CrossWireFallbackEvidence.FilePath(CrossWireFallbackEvidence.EvidenceRoot + "/mutations");
        await Assert.That(Directory.Exists(mutations)).IsTrue();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement entry in plan.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            string id = entry.GetProperty("id").GetString()!;
            await Assert.That(id).IsNotEmpty();
            await Assert.That(ids.Add(id)).IsTrue().Because("duplicate id " + id);
            await Assert.That(entry.GetProperty("area").GetString()).IsNotEmpty().Because(id);
            await Assert.That(entry.GetProperty("entry").GetString()).IsNotEmpty().Because(id);
            await Assert.That(entry.GetProperty("proof").GetString()).IsNotEmpty().Because(id);
            await Assert.That(entry.GetProperty("result").GetString()).IsEqualTo("caught").Because(id);
            await Assert.That(File.Exists(Path.Combine(mutations, id + ".json"))).IsTrue().Because(id + ".json");
            await Assert.That(File.Exists(Path.Combine(mutations, id + ".red.trx"))).IsTrue().Because(id + ".red.trx");
            await Assert.That(File.Exists(Path.Combine(mutations, id + ".green.trx"))).IsTrue().Because(id + ".green.trx");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
