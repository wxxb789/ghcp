using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class CrossWireThresholdsTests
{
    private const string EvidenceRoot = "docs/evidence/0010b-cross-wire-cells";

    [Test, Timeout(10_000)]
    public async Task ThresholdsMatchContract(CancellationToken ct)
    {
        string committed = await File.ReadAllTextAsync(
            CrossWireEvidence.FilePath(EvidenceRoot + "/count-thresholds.json"),
            ct);
        string oracle = await File.ReadAllTextAsync(
            CrossWireEvidence.FilePath(EvidenceRoot + "/probes/count-thresholds.oracle.json"),
            ct);
        await Assert.That(FixtureJson.CanonicalEqual(committed, oracle)).IsTrue().Because("thresholds drifted");
        using JsonDocument document = JsonDocument.Parse(committed);
        await Assert.That(document.RootElement.GetArrayLength()).IsEqualTo(18);
        foreach (JsonElement entry in document.RootElement.EnumerateArray())
        {
            await Assert.That(entry.GetProperty("class").GetString()).IsNotEmpty();
            await Assert.That(entry.GetProperty("project").GetString()).IsNotEmpty();
            await Assert.That(entry.GetProperty("threshold").GetInt32()).IsGreaterThan(0);
        }
    }
}

internal static class CrossWireEvidence
{
    internal static string RepositoryRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory, "Ghcp.slnx")))
        {
            directory = Path.GetDirectoryName(directory);
        }

        return directory ?? throw new InvalidOperationException("Repository root not found.");
    }

    internal static string FilePath(string relative) => System.IO.Path.Combine(RepositoryRoot(), relative);

    internal static string Sha256(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
    }
}
