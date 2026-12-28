using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class EmbeddingsImageMutationPlanTests
{
    [Test]
    public async Task MutationPlanIsUniqueCaughtAndHasLogs(CancellationToken ct)
    {
        string root = EmbeddingsImageEvidence.Root();
        string path = Path.Combine(root, EmbeddingsImageEvidence.Probes, "mutation-plan.json");
        if (!File.Exists(path))
        {
            return;
        }

        using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(path, ct));
        JsonElement plan = document.RootElement;
        await Assert.That(plan.GetArrayLength()).IsEqualTo(14);
        var ids = new List<string>();
        foreach (JsonElement entry in plan.EnumerateArray())
        {
            string id = entry.GetProperty("id").GetString()!;
            string area = entry.GetProperty("area").GetString()!;
            string description = entry.GetProperty("entry").GetString()!;
            string proof = entry.GetProperty("proof").GetString()!;
            string result = entry.GetProperty("result").GetString()!;
            await Assert.That(ids.Contains(id)).IsFalse().Because($"duplicate {id}");
            ids.Add(id);
            await Assert.That(string.IsNullOrEmpty(area)).IsFalse();
            await Assert.That(string.IsNullOrEmpty(description)).IsFalse();
            await Assert.That(string.IsNullOrEmpty(proof)).IsFalse();
            await Assert.That(result).IsEqualTo("caught").Because(id);
            foreach (string color in new[] { "red", "green" })
            {
                string log = Path.Combine(root, EmbeddingsImageEvidence.Mutations, $"{id}.{color}.trx");
                await Assert.That(File.Exists(log)).IsTrue().Because(log);
                await Assert.That(new FileInfo(log).Length).IsGreaterThan(0).Because(log);
            }

            string record = Path.Combine(root, EmbeddingsImageEvidence.Mutations, $"{id}.json");
            using JsonDocument recordDocument = JsonDocument.Parse(await File.ReadAllBytesAsync(record, ct));
            JsonElement descriptor = recordDocument.RootElement;
            await Assert.That(descriptor.GetProperty("schema").GetInt32()).IsEqualTo(2);
            await Assert.That(descriptor.GetProperty("commit").GetString()!.Length).IsEqualTo(40);
            await Assert.That(string.IsNullOrWhiteSpace(descriptor.GetProperty("command").GetString())).IsFalse();
            await Assert.That(descriptor.GetProperty("mutation").GetProperty("path").GetString()).IsNotNull();
            await Assert.That(descriptor.GetProperty("mutation").GetProperty("old").GetString())
                .IsNotEqualTo(descriptor.GetProperty("mutation").GetProperty("new").GetString());
            await Assert.That(descriptor.GetProperty("restored").GetProperty("path").GetString())
                .IsEqualTo(descriptor.GetProperty("mutation").GetProperty("path").GetString());
            await Assert.That(descriptor.GetProperty("restored").GetProperty("line").GetInt32())
                .IsEqualTo(descriptor.GetProperty("mutation").GetProperty("line").GetInt32());
        }

        for (int index = 1; index <= 14; index++)
        {
            await Assert.That(ids).Contains($"e{index:D2}");
        }
    }
}
