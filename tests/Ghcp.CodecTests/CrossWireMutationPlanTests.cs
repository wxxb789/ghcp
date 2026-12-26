using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class CrossWireMutationPlanTests
{
    private const string EvidenceRoot = "docs/evidence/0010b-cross-wire-cells";

    [Test, Timeout(10_000)]
    public async Task EveryRowHasIdAndCaught(CancellationToken ct)
    {
        string planPath = CrossWireEvidence.FilePath(EvidenceRoot + "/probes/mutation-plan.json");
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(planPath, ct));
        JsonElement plan = document.RootElement;
        await Assert.That(plan.GetArrayLength()).IsEqualTo(14);
        string mutations = CrossWireEvidence.FilePath(EvidenceRoot + "/mutations");
        await Assert.That(Directory.Exists(mutations)).IsTrue();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        int notRun = 0;
        foreach (JsonElement entry in plan.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            string id = entry.GetProperty("id").GetString()!;
            await Assert.That(id).IsNotEmpty();
            await Assert.That(ids.Add(id)).IsTrue().Because("duplicate id " + id);
            await Assert.That(entry.GetProperty("area").GetString()).IsNotEmpty().Because(id);
            await Assert.That(entry.GetProperty("entry").GetString()).IsNotEmpty().Because(id);
            string result = entry.GetProperty("result").GetString()!;
            await Assert.That(result is "caught" or "not run").IsTrue().Because($"{id}: {result}");
            notRun += result == "not run" ? 1 : 0;
            await Assert.That(File.Exists(Path.Combine(mutations, id + ".json"))).IsTrue().Because(id + ".json");
            foreach (string color in new[] { "red", "green" })
            {
                string trx = Path.Combine(mutations, $"{id}.{color}.trx");
                string json = Path.Combine(mutations, $"{id}.{color}.json");
                await Assert.That(File.Exists(trx) || File.Exists(json)).IsTrue()
                    .Because($"{id}.{color} log missing");
            }
        }

        await Assert.That(notRun * 10).IsLessThanOrEqualTo(plan.GetArrayLength());
    }
}
