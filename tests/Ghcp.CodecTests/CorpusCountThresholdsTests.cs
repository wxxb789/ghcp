using System.Text.Json;
using System.Text;
using static Ghcp.CodecTests.TranslationOracleFiles;

namespace Ghcp.CodecTests;

/// <summary>
/// The committed 0007b filtered-count thresholds must equal the R-COUNTS literals the goal's own
/// Markdown parser extracts into `probes/count-thresholds.oracle.json`.
/// </summary>
public sealed class CorpusCountThresholdsTests
{
    private sealed record ThresholdRow(string className, string project, int threshold);

    private static ThresholdRow[] Rows(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateArray()
            .Select(static entry => new ThresholdRow(
                entry.GetProperty("class").GetString()!,
                entry.GetProperty("project").GetString()!,
                entry.GetProperty("threshold").GetInt32()))
            .OrderBy(static entry => entry.project, StringComparer.Ordinal)
            .ThenBy(static entry => entry.className, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool SameThreshold(int committed, int oracle) => committed == oracle;

    internal static bool ThresholdsMatch(string committedJson, string oracleJson)
    {
        ThresholdRow[] actual = Rows(committedJson);
        ThresholdRow[] expected = Rows(oracleJson);
        if (actual.Length != expected.Length)
        {
            return false;
        }

        for (int index = 0; index < expected.Length; index++)
        {
            if (!string.Equals(actual[index].className, expected[index].className, StringComparison.Ordinal)
                || !string.Equals(actual[index].project, expected[index].project, StringComparison.Ordinal)
                || !SameThreshold(actual[index].threshold, expected[index].threshold))
            {
                return false;
            }
        }

        return true;
    }

    internal static string LowerFirstThreshold(string json)
    {
        ThresholdRow[] rows = Rows(json);
        rows[0] = rows[0] with { threshold = rows[0].threshold - 1 };
        var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (ThresholdRow row in rows)
            {
                writer.WriteStartObject();
                writer.WriteString("class", row.className);
                writer.WriteString("project", row.project);
                writer.WriteNumber("threshold", row.threshold);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    [Test, Timeout(10_000)]
    public async Task ThresholdsMatchTheGoalLiterals(CancellationToken ct)
    {
        string evidence = Path.Combine(RepoRoot(), "docs", "evidence", "0007b-real-request-corpus");
        string committed = File.ReadAllText(Path.Combine(evidence, "count-thresholds.json"));
        string oracle = File.ReadAllText(Path.Combine(evidence, "probes", "count-thresholds.oracle.json"));

        await Assert.That(ThresholdsMatch(committed, oracle)).IsTrue()
            .Because("trx-counts thresholds must match the goal document's filtered-count list entry for entry.");
        await Assert.That(ThresholdsMatch(LowerFirstThreshold(oracle), oracle)).IsFalse()
            .Because("a lowered threshold must not be accepted.");
    }
}
