using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// The committed threshold file equals the parsed contract table entry for entry, so lowering a
/// threshold reds this suite instead of being recorded as a mutation.
/// </summary>
public sealed class MessagesToResponsesThresholdsTests
{
    [Test, Timeout(10_000)]
    public async Task CommittedThresholdsEqualTheParsedContract(CancellationToken ct)
    {
        string committedPath = MessagesToResponsesEvidence.Path(
            "docs/evidence/0009-messages-responses-translation/count-thresholds.json");
        string oraclePath = MessagesToResponsesEvidence.Path(
            "docs/evidence/0009-messages-responses-translation/probes/count-thresholds.oracle.json");
        string committed = await File.ReadAllTextAsync(committedPath, ct);
        string oracle = await File.ReadAllTextAsync(oraclePath, ct);
        await Assert.That(FixtureJson.CanonicalEqual(committed, oracle)).IsTrue().Because("thresholds drifted");

        using JsonDocument document = JsonDocument.Parse(committed);
        await Assert.That(document.RootElement.GetArrayLength()).IsEqualTo(13);
        foreach (JsonElement entry in document.RootElement.EnumerateArray())
        {
            await Assert.That(entry.TryGetProperty("class", out _)).IsTrue();
            await Assert.That(entry.TryGetProperty("project", out _)).IsTrue();
            await Assert.That(entry.GetProperty("threshold").GetInt32()).IsGreaterThan(0);
        }
    }
}
