using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class RequestPolicyMutationPlanTests
{
    [Test, Timeout(10_000)]
    public async Task EveryPlannedMutationIsCaughtWithBothLogs(CancellationToken ct)
    {
        string planPath = RequestPolicyEvidence.FilePath(RequestPolicyEvidence.ProbesRoot + "/mutation-plan.json");
        if (!File.Exists(planPath))
        {
            return;
        }

        using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(planPath, ct));
        JsonElement plan = document.RootElement;
        await Assert.That(plan.GetArrayLength()).IsEqualTo(12);
        string mutations = RequestPolicyEvidence.FilePath(RequestPolicyEvidence.EvidenceRoot + "/mutations");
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
            string result = entry.GetProperty("result").GetString()!;
            await Assert.That(result).IsEqualTo("caught").Because(id);
            await Assert.That(File.Exists(Path.Combine(mutations, id + ".json"))).IsTrue().Because(id + ".json");
            await Assert.That(File.Exists(Path.Combine(mutations, id + ".red.trx"))).IsTrue().Because(id + ".red.trx");
            await Assert.That(File.Exists(Path.Combine(mutations, id + ".green.trx"))).IsTrue().Because(id + ".green.trx");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
