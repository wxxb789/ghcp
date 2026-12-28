using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class DashboardContractMutationPlanTests
{
    [Test]
    public async Task MutationPlanIsUniqueCaughtAndHasLogs(CancellationToken ct)
    {
        string path = Path.Combine(DashboardContractEvidence.Root(), DashboardContractEvidence.Probes, "mutation-plan.json");
        if (!File.Exists(path))
        {
            return;
        }

        using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(path, ct));
        JsonElement plan = document.RootElement;
        await Assert.That(plan.GetArrayLength()).IsEqualTo(2);
        var ids = new List<string>();
        foreach (JsonElement entry in plan.EnumerateArray())
        {
            string id = entry.GetProperty("id").GetString()!;
            string area = entry.GetProperty("area").GetString()!;
            string description = entry.GetProperty("entry").GetString()!;
            string result = entry.GetProperty("result").GetString()!;
            await Assert.That(ids.Contains(id)).IsFalse().Because($"duplicate {id}");
            ids.Add(id);
            await Assert.That(string.IsNullOrEmpty(area)).IsFalse();
            await Assert.That(string.IsNullOrEmpty(description)).IsFalse();
            await Assert.That(result).IsEqualTo("caught").Because(id);
            foreach (string color in new[] { "red", "green" })
            {
                string log = Path.Combine(DashboardContractEvidence.Root(), DashboardContractEvidence.Mutations, $"{id}.{color}.trx");
                await Assert.That(File.Exists(log)).IsTrue().Because(log);
                await Assert.That(new FileInfo(log).Length).IsGreaterThan(0).Because(log);
            }

            string record = Path.Combine(DashboardContractEvidence.Root(), DashboardContractEvidence.Mutations, $"{id}.json");
            using JsonDocument recordDocument = JsonDocument.Parse(await File.ReadAllBytesAsync(record, ct));
            await Assert.That(recordDocument.RootElement.GetProperty("schema").GetInt32()).IsEqualTo(2);
            await Assert.That(recordDocument.RootElement.GetProperty("mutation").GetProperty("path").GetString()).IsNotNull();
            await Assert.That(recordDocument.RootElement.GetProperty("mutation").GetProperty("old").GetString())
                .IsNotEqualTo(recordDocument.RootElement.GetProperty("mutation").GetProperty("new").GetString());
        }

        foreach (string expected in new[] { "r01", "x01" })
        {
            await Assert.That(ids).Contains(expected);
        }
    }
}
