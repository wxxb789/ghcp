using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// The 24 parsed mapping rows of the reference doc against the request fixtures: each table's rows,
/// its fixture-to-row bijection and the outcome both sides declare, plus the 25 declared extras that
/// name no row.
/// </summary>
public sealed class MessagesToResponsesMatrixCoverageTests
{
    private static string OraclePath =>
        MessagesToResponsesEvidence.Path("tests/Ghcp.CodecTests/Fixtures/MessagesToResponses/matrix-rows.oracle.json");

    private static List<(string Table, string Row, string Outcome)> Rows()
    {
        using JsonDocument document = MessagesToResponsesEvidence.ReadManifest(OraclePath);
        var rows = new List<(string, string, string)>();
        foreach (JsonElement row in document.RootElement.EnumerateArray())
        {
            rows.Add((
                row.GetProperty("table").GetString()!,
                row.GetProperty("row").GetString()!,
                row.GetProperty("outcome").GetString()!));
        }

        return rows;
    }

    private static List<(string? Table, string? Row, string? Outcome, string Name)> FixtureRows()
    {
        string directory = MessagesToResponsesEvidence.Path("tests/Ghcp.CodecTests/Fixtures/MessagesToResponses");
        var rows = new List<(string?, string?, string?, string)>();
        foreach (string path in Directory.EnumerateFiles(directory, "*.meta.json").Order(StringComparer.Ordinal))
        {
            string name = Path.GetFileName(path)[..^".meta.json".Length];
            using JsonDocument meta = MessagesToResponsesEvidence.ReadManifest(path);
            if (!meta.RootElement.TryGetProperty("matrixRow", out JsonElement matrixRow)
                || matrixRow.ValueKind == JsonValueKind.Null)
            {
                rows.Add((null, null, null, name));
                continue;
            }

            rows.Add((
                matrixRow.GetProperty("table").GetString(),
                matrixRow.GetProperty("row").GetString(),
                matrixRow.GetProperty("outcome").GetString(),
                name));
        }

        return rows;
    }

    public static IEnumerable<string> Tables() => ["exact", "policy", "unsupported"];

    [Test, MethodDataSource(nameof(Tables)), Timeout(10_000)]
    public async Task TableRowsBietEachFixtureExactlyOnce(string table, CancellationToken ct)
    {
        List<(string Table, string Row, string Outcome)> all = Rows();
        await Assert.That(all.Count).IsEqualTo(24).Because(table);
        List<(string Table, string Row, string Outcome)> rows = all.FindAll(row => row.Table == table);
        List<(string? Table, string? Row, string? Outcome, string Name)> fixtures = FixtureRows();

        // 11 exact rows, 10 policy rows, 3 unsupported items.
        await Assert.That(rows.Count).IsEqualTo(table switch { "exact" => 11, "policy" => 10, _ => 3 }).Because(table);
        foreach ((string rowTable, string rowName, string outcome) in rows)
        {
            var matches = fixtures.FindAll(fixture => fixture.Table == rowTable && fixture.Row == rowName);
            await Assert.That(matches.Count).IsEqualTo(1)
                .Because($"{table}/{rowName} ({outcome}): {string.Join(", ", matches.ConvertAll(match => match.Name))}");
            // The fixture's own claim has to agree with the parsed table: a row that silently turns
            // `Lossy` into `Exact` (or the reverse) fails here instead of restating itself.
            await Assert.That(matches[0].Outcome).IsEqualTo(outcome)
                .Because($"{table}/{rowName}: the fixture declares {matches[0].Outcome}, the parsed row says {outcome}");
        }

        // The 25 declared extras name no row, and every named fixture names a row of its own table.
        var extras = fixtures.FindAll(fixture => fixture.Table is null);
        await Assert.That(extras.Count).IsEqualTo(25).Because(table);
        await Assert.That(fixtures.Count).IsEqualTo(24 + 25).Because(table);
        foreach ((string? fixtureTable, string? fixtureRow, string? _, string name) in fixtures)
        {
            if (fixtureTable is not null && fixtureTable == table)
            {
                await Assert.That(rows.Exists(row => row.Row == fixtureRow)).IsTrue().Because(name);
            }
        }
    }
}
