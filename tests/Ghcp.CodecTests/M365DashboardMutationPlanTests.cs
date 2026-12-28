using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class M365DashboardMutationPlanTests
{
    [Test]
    public async Task EveryRowHasIdAndCaught(CancellationToken ct)
    {
        string path = Path.Combine(M365DashboardEvidence.Root(), M365DashboardEvidence.Probes, "mutation-plan.json");
        if (!File.Exists(path))
        {
            return;
        }

        using JsonDocument plan = JsonDocument.Parse(await File.ReadAllBytesAsync(path, ct));
        JsonElement entries = plan.RootElement;
        await Assert.That(entries.GetArrayLength()).IsEqualTo(7);

        var ids = new List<string>();
        foreach (JsonElement entry in entries.EnumerateArray())
        {
            string id = entry.GetProperty("id").GetString()!;
            string area = entry.GetProperty("area").GetString()!;
            string description = entry.GetProperty("entry").GetString()!;
            string result = entry.GetProperty("result").GetString()!;
            await Assert.That(string.IsNullOrWhiteSpace(id)).IsFalse();
            await Assert.That(ids.Contains(id)).IsFalse().Because($"duplicate mutation id {id}");
            ids.Add(id);
            await Assert.That(string.IsNullOrWhiteSpace(area)).IsFalse().Because(id);
            await Assert.That(string.IsNullOrWhiteSpace(description)).IsFalse().Because(id);
            await Assert.That(result).IsEqualTo("caught").Because(id);
            foreach (string color in new[] { "red", "green" })
            {
                string log = Path.Combine(M365DashboardEvidence.Root(), M365DashboardEvidence.Mutations, $"{id}.{color}.trx");
                await Assert.That(File.Exists(log)).IsTrue().Because(log);
                await Assert.That(new FileInfo(log).Length).IsGreaterThan(0).Because(log);
            }

            string record = Path.Combine(M365DashboardEvidence.Root(), M365DashboardEvidence.Mutations, id + ".json");
            using JsonDocument recordDocument = JsonDocument.Parse(await File.ReadAllBytesAsync(record, ct));
            JsonElement root = recordDocument.RootElement;
            await Assert.That(root.GetProperty("schema").GetInt32()).IsEqualTo(2);
            await Assert.That(root.GetProperty("mutation").GetProperty("path").GetString()).IsNotNull();
            await Assert.That(root.GetProperty("mutation").GetProperty("old").GetString())
                .IsNotEqualTo(root.GetProperty("mutation").GetProperty("new").GetString());
        }

        foreach (string expected in new[] { "c01", "c02", "m01", "m02", "m03", "d01", "d02" })
        {
            await Assert.That(ids).Contains(expected);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
