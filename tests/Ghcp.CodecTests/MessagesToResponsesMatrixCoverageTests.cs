using System.Text.Json;

namespace Ghcp.CodecTests;

/// <summary>
/// The 24 parsed mapping rows of the reference doc against the request fixtures: every oracle row has
/// exactly one fixture whose <c>meta.matrixRow</c> names it, and the 23 declared extras carry <c>null</c>.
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

    private static List<(string? Table, string? Row, string Name)> FixtureRows()
    {
        string directory = MessagesToResponsesEvidence.Path("tests/Ghcp.CodecTests/Fixtures/MessagesToResponses");
        var rows = new List<(string?, string?, string)>();
        foreach (string path in Directory.EnumerateFiles(directory, "*.meta.json").Order(StringComparer.Ordinal))
        {
            string name = Path.GetFileName(path)[..^".meta.json".Length];
            using JsonDocument meta = MessagesToResponsesEvidence.ReadManifest(path);
            if (!meta.RootElement.TryGetProperty("matrixRow", out JsonElement matrixRow)
                || matrixRow.ValueKind == JsonValueKind.Null)
            {
                rows.Add((null, null, name));
                continue;
            }

            rows.Add((
                matrixRow.GetProperty("table").GetString(),
                matrixRow.GetProperty("row").GetString(),
                name));
        }

        return rows;
    }

    public static IEnumerable<string> Tables() => ["exact", "policy", "unsupported"];

    [Test, MethodDataSource(nameof(Tables)), Timeout(10_000)]
    public async Task EveryRowHasExactlyOneFixture(string table, CancellationToken ct)
    {
        List<(string Table, string Row, string Outcome)> all = Rows();
        List<(string? Table, string? Row, string Name)> fixtures = FixtureRows();
        List<(string Table, string Row, string Outcome)> rows = all.FindAll(row => row.Table == table);
        await Assert.That(rows.Count).IsGreaterThan(0).Because(table);
        foreach ((string rowTable, string rowName, string outcome) in rows)
        {
            var matches = fixtures.FindAll(fixture => fixture.Table == rowTable && fixture.Row == rowName);
            await Assert.That(matches.Count).IsEqualTo(1)
                .Because($"{table}/{rowName} ({outcome}): {string.Join(", ", matches.ConvertAll(match => match.Name))}");
        }

        foreach ((string? fixtureTable, string? fixtureRow, string name) in fixtures)
        {
            if (fixtureTable is not null && fixtureTable == table)
            {
                await Assert.That(rows.Exists(row => row.Row == fixtureRow)).IsTrue().Because(name);
            }
        }
    }

    [Test, Timeout(10_000)]
    public async Task OracleCountsAndExtrasMatchTheContract(CancellationToken ct)
    {
        List<(string Table, string Row, string Outcome)> rows = Rows();
        await Assert.That(rows.Count).IsEqualTo(24);
        await Assert.That(rows.FindAll(row => row.Table == "exact").Count).IsEqualTo(11);
        await Assert.That(rows.FindAll(row => row.Table == "policy").Count).IsEqualTo(10);
        await Assert.That(rows.FindAll(row => row.Table == "unsupported").Count).IsEqualTo(3);

        List<(string? Table, string? Row, string Name)> fixtures = FixtureRows();
        int extras = fixtures.FindAll(fixture => fixture.Table is null).Count;
        await Assert.That(extras).IsEqualTo(23);
        await Assert.That(fixtures.Count).IsEqualTo(24 + 23);
        foreach ((string? table, string? row, string name) in fixtures)
        {
            if (table is null)
            {
                continue;
            }

            await Assert.That(rows.Exists(candidate => candidate.Table == table && candidate.Row == row))
                .IsTrue()
                .Because($"{name} names an unknown row {table}/{row}");
        }
    }

    [Test, Timeout(10_000)]
    public async Task UnsupportedRowsAreTheThreeListedItems(CancellationToken ct)
    {
        List<(string Table, string Row, string Outcome)> rows = Rows();
        var unsupported = rows.FindAll(row => row.Table == "unsupported");
        var listed = new List<string>
        {
            "stop_sequences",
            "service_tier",
            "Anthropic built-in/toolset definitions (unsupported_server_tool)",
        };
        await Assert.That(unsupported.Count).IsEqualTo(listed.Count);
        foreach (string row in listed)
        {
            await Assert.That(unsupported.Exists(candidate => candidate.Row == row)).IsTrue().Because(row);
        }

        foreach ((string _, string row, string outcome) in unsupported)
        {
            await Assert.That(outcome).IsEqualTo("Unsupported");
            List<(string? Table, string? Row, string Name)> fixtures = FixtureRows();
            await Assert.That(fixtures.Exists(fixture => fixture.Table == "unsupported" && fixture.Row == row))
                .IsTrue()
                .Because(row);
        }
    }
}
