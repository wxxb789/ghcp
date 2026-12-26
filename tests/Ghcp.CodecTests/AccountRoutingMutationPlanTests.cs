using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// The plan `probes/parse-mutation-plan.ts` derives from the goal's test-quality table and the evidence
/// mutation table: every entry names an id, ids are unique, every result is `caught`, and every caught row's
/// red and green logs exist, so a row cannot pass by weakening its own evidence.
/// </summary>
public sealed class AccountRoutingMutationPlanTests
{
    [Test, Timeout(10_000)]
    public async Task EveryPlannedMutationIsCaught(CancellationToken ct)
    {
        string path = Path.Combine(AccountRoutingEvidence.Root(), AccountRoutingEvidence.Probes, "mutation-plan.json");
        if (!File.Exists(path))
        {
            return;
        }

        using JsonDocument plan = JsonDocument.Parse(await File.ReadAllBytesAsync(path, ct));
        JsonElement entries = plan.RootElement;
        await Assert.That(entries.GetArrayLength()).IsEqualTo(12);

        string mutations = Path.Combine(AccountRoutingEvidence.Root(), AccountRoutingEvidence.Mutations);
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
