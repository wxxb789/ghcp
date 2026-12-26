using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class ResponsesChatBridgeThresholdsTests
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
    public async Task CommittedThresholdsEqualTheParsedContract(CancellationToken ct)
    {
        string committed = await File.ReadAllTextAsync(
            RepositoryPath(EvidenceRoot + "/count-thresholds.json"), ct);
        string oracle = await File.ReadAllTextAsync(
            RepositoryPath(EvidenceRoot + "/probes/count-thresholds.oracle.json"), ct);
        await Assert.That(FixtureJson.CanonicalEqual(committed, oracle)).IsTrue().Because("thresholds drifted");
        using JsonDocument document = JsonDocument.Parse(committed);
        await Assert.That(document.RootElement.GetArrayLength()).IsEqualTo(11);
        foreach (JsonElement entry in document.RootElement.EnumerateArray())
        {
            await Assert.That(entry.GetProperty("class").GetString()).IsNotEmpty();
            await Assert.That(entry.GetProperty("project").GetString()).IsNotEmpty();
            await Assert.That(entry.GetProperty("threshold").GetInt32()).IsGreaterThan(0);
        }
    }
}
