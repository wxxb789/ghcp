using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class AccountRegistryMutationPlanTests
{
    [Test, Timeout(10_000)]
    public async Task EveryPlannedMutationIsCaught(CancellationToken ct)
    {
        string path = Path.Combine(AccountRegistryEvidence.Root(), AccountRegistryEvidence.Probes, "mutation-plan.json");
        if (!File.Exists(path))
        {
            return;
        }

        using JsonDocument plan = JsonDocument.Parse(await File.ReadAllBytesAsync(path, ct));
        JsonElement entries = plan.RootElement;
        await Assert.That(entries.GetArrayLength()).IsEqualTo(21);

        string mutations = Path.Combine(AccountRegistryEvidence.Root(), AccountRegistryEvidence.Mutations);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement entry in entries.EnumerateArray())
        {
            string id = entry.GetProperty("id").GetString()!;
            await Assert.That(string.IsNullOrWhiteSpace(id)).IsFalse()
                .Because(entry.GetProperty("entry").GetString()!);
            await Assert.That(ids.Add(id)).IsTrue().Because($"duplicate mutation id {id}");
            await Assert.That(entry.GetProperty("result").GetString()).IsEqualTo("caught").Because(id);
            foreach (string color in new[] { "red", "green" })
            {
                string[] logs = Directory.GetFiles(mutations, $"{id}.{color}.*");
                await Assert.That(logs.Length).IsEqualTo(1).Because($"{id} {color} log");
            }

            await Assert.That(File.Exists(Path.Combine(mutations, id + ".json"))).IsTrue().Because($"{id} descriptor");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
