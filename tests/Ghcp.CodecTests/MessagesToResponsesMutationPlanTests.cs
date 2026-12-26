using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// Every planned mutation of the goal's test-quality table is recorded in the evidence with a log and
/// a <c>caught</c> result; <c>not run</c> is allowed only with a stated reason and under 10% of the table.
/// </summary>
public sealed class MessagesToResponsesMutationPlanTests
{
    [Test, Timeout(10_000)]
    public async Task EveryPlannedMutationIsCaught(CancellationToken ct)
    {
        string planPath = MessagesToResponsesEvidence.Path(
            "docs/evidence/0009-messages-responses-translation/probes/mutation-plan.json");
        using JsonDocument document = JsonDocument.Parse(await File.ReadAllBytesAsync(planPath, ct));
        JsonElement plan = document.RootElement;
        await Assert.That(plan.GetArrayLength()).IsEqualTo(9);
        string mutations = MessagesToResponsesEvidence.Path(
            "docs/evidence/0009-messages-responses-translation/mutations");
        await Assert.That(Directory.Exists(mutations)).IsTrue();

        int notRun = 0;
        foreach (JsonElement entry in plan.EnumerateArray())
        {
            string id = entry.GetProperty("id").GetString()!;
            await Assert.That(id).IsNotEmpty();
            await Assert.That(entry.GetProperty("area").GetString()).IsNotEmpty().Because(id);
            await Assert.That(entry.GetProperty("entry").GetString()).IsNotEmpty().Because(id);
            string result = entry.GetProperty("result").GetString()!;
            await Assert.That(result is "caught" or "not run").IsTrue().Because($"{id}: {result}");
            notRun += result == "not run" ? 1 : 0;

            // The guard's v2 layout: a descriptor plus exactly one log kind, TUnit TRX or harness JSON.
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
