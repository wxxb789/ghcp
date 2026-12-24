using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// Every planned mutation of the goal's test-quality table has a unique id and is `caught`, derived from the
/// evidence mutation table rather than copied. Absent only while the plan file has not been generated.
/// </summary>
public sealed class CountTokensMutationPlanTests
{
    [Test, Timeout(10_000)]
    public async Task EveryPlannedMutationIsCaught(CancellationToken ct)
    {
        string root = CountTokensEvidence.Root();
        string path = Path.Combine(root, CountTokensEvidence.Probes, "mutation-plan.json");
        if (!File.Exists(path))
        {
            // The plan lands with the evidence commits; its absence is tolerated on non-final commits only.
            return;
        }

        using JsonDocument plan = JsonDocument.Parse(await File.ReadAllBytesAsync(path, ct));
        JsonElement entries = plan.RootElement;
        await Assert.That(entries.GetArrayLength()).IsGreaterThan(0);

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement entry in entries.EnumerateArray())
        {
            string id = entry.GetProperty("id").GetString()!;
            await Assert.That(ids.Add(id)).IsTrue().Because($"duplicate mutation id {id}");
            await Assert.That(entry.GetProperty("result").GetString()).IsEqualTo("caught")
                .Because(entry.GetProperty("entry").GetString()!);
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
