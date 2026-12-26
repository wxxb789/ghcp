using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// Every planned mutation of Goal 0010a is recorded in the evidence with a log and a caught result;
/// not run is allowed only under 10% of the table.
/// </summary>
public sealed class ResponsesChatBridgeMutationPlanTests
{
    private const string EvidenceRoot = "docs/evidence/0010a-responses-chat-bridge";

    private static string RepositoryPath(string relative)
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory, "Ghcp.slnx")))
        {
            directory = Path.GetDirectoryName(directory);
        }

        return Path.Combine(directory ?? throw new InvalidOperationException("Repository root not found."), relative);
    }

    [Test, Timeout(10_000)]
    public async Task EveryPlannedMutationIsCaught(CancellationToken ct)
    {
        string planPath = RepositoryPath(EvidenceRoot + "/probes/mutation-plan.json");
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(planPath, ct));
        JsonElement plan = document.RootElement;
        await Assert.That(plan.GetArrayLength()).IsEqualTo(14);
        string mutations = RepositoryPath(EvidenceRoot + "/mutations");
        await Assert.That(Directory.Exists(mutations)).IsTrue();

        int notRun = 0;
        foreach (JsonElement entry in plan.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            string id = entry.GetProperty("id").GetString()!;
            await Assert.That(id).IsNotEmpty();
            await Assert.That(entry.GetProperty("area").GetString()).IsNotEmpty().Because(id);
            await Assert.That(entry.GetProperty("entry").GetString()).IsNotEmpty().Because(id);
            string result = entry.GetProperty("result").GetString()!;
            await Assert.That(result is "caught" or "not run").IsTrue().Because($"{id}: {result}");
            notRun += result == "not run" ? 1 : 0;

            await Assert.That(File.Exists(Path.Combine(mutations, id + ".json"))).IsTrue().Because(id + ".json");
            string kind = File.Exists(Path.Combine(mutations, id + ".red.trx")) ? "trx" : "json";
            await Assert.That(File.Exists(Path.Combine(mutations, id + ".red." + kind)))
                .IsTrue()
                .Because($"{id}: no red log of kind {kind}");
            foreach (string color in new[] { "red", "green" })
            {
                await Assert.That(File.Exists(Path.Combine(mutations, $"{id}.{color}.{kind}")))
                    .IsTrue()
                    .Because($"{id}.{color}.{kind}");
            }
        }

        await Assert.That(notRun * 10).IsLessThanOrEqualTo(plan.GetArrayLength());
    }
}
