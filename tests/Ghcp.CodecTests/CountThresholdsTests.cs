using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// The filtered counts of goal 0007b, item 6, as a contract literal. The file is the one `trx-counts` applies;
/// this test fails when the file and the list drift apart.
/// </summary>
public sealed class CountThresholdsTests
{
    private static readonly (string Class, string Project, int Threshold)[] Contract =
    [
        ("CorpusTests", "Ghcp.CodecTests", 68),
        ("CorpusLayout", "Ghcp.CodecTests", 3),
        ("CorpusProvenance", "Ghcp.CodecTests", 3),
        ("TranslationOracleProvenance", "Ghcp.CodecTests", 3),
        ("FidelityLists", "Ghcp.CodecTests", 6),
        ("CaptureMockException", "Ghcp.HostTests", 13),
        ("CaptureWorkflow", "Ghcp.HostTests", 1),
        ("CountThresholds", "Ghcp.CodecTests", 1),
        ("RedactorStructure", "Ghcp.CodecTests", 3),
    ];

    [Test, Timeout(10_000)]
    public async Task ThresholdFileEqualsTheContractList(CancellationToken ct)
    {
        string path = Path.Combine(
            TranslationOracleFiles.RepoRoot(),
            "docs",
            "evidence",
            "0007b-real-request-corpus",
            "count-thresholds.json");

        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
        var entries = document.RootElement.EnumerateArray()
            .Select(static entry => (
                entry.GetProperty("class").GetString()!,
                entry.GetProperty("project").GetString()!,
                entry.GetProperty("threshold").GetInt32()))
            .OrderBy(static entry => entry.Item2, StringComparer.Ordinal)
            .ThenBy(static entry => entry.Item1, StringComparer.Ordinal)
            .ToArray();

        var expected = Contract
            .OrderBy(static entry => entry.Project, StringComparer.Ordinal)
            .ThenBy(static entry => entry.Class, StringComparer.Ordinal)
            .ToArray();

        await Assert.That(string.Join(";", entries.Select(static entry => $"{entry.Item2}/{entry.Item1}={entry.Item3}")))
            .IsEqualTo(string.Join(";", expected.Select(static entry => $"{entry.Project}/{entry.Class}={entry.Threshold}")));
    }
}
