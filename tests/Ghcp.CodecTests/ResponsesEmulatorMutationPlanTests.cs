using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class ResponsesEmulatorMutationPlanTests
{
    [Test, Timeout(10_000)]
    public async Task EveryRowHasIdAndCaught(CancellationToken ct)
    {
        string planPath = ResponsesEmulatorEvidence.FilePath(
            ResponsesEmulatorEvidence.ProbesRoot + "/mutation-plan.json");
        await Assert.That(File.Exists(planPath)).IsTrue();
        using JsonDocument plan = JsonDocument.Parse(await File.ReadAllBytesAsync(planPath, ct));
        var rows = plan.RootElement.EnumerateArray().Select(static row => (
            Area: row.GetProperty("area").GetString()!,
            Entry: row.GetProperty("entry").GetString()!,
            Id: row.GetProperty("id").GetString()!,
            Result: row.GetProperty("result").GetString()!)).ToList();
        await Assert.That(rows.Count).IsEqualTo(19);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string area, string entry, string id, string result) in rows)
        {
            await Assert.That(id).Matches(@"^e\d{3}$");
            await Assert.That(ids.Add(id)).IsTrue().Because(id);
            await Assert.That(area).IsNotEmpty().Because(id);
            await Assert.That(entry).IsNotEmpty().Because(id);
            await Assert.That(result).IsEqualTo("caught").Because(id);
            foreach (string color in new[] { "red", "green" })
            {
                string log = ResponsesEmulatorEvidence.FilePath(
                    ResponsesEmulatorEvidence.MutationsRoot + "/" + id + "." + color + ".trx");
                await Assert.That(File.Exists(log)).IsTrue().Because(log);
                await Assert.That(new FileInfo(log).Length).IsGreaterThan(0).Because(log);
            }

            string descriptor = ResponsesEmulatorEvidence.FilePath(
                ResponsesEmulatorEvidence.MutationsRoot + "/" + id + ".json");
            await Assert.That(File.Exists(descriptor)).IsTrue().Because(descriptor);
        }

        for (int index = 1; index <= 19; index++)
        {
            await Assert.That(ids.Contains($"e{index:D3}")).IsTrue().Because($"e{index:D3}");
        }

        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }
}
