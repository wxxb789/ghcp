using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class ResponsesChatBridgeMatrixCoverageTests
{
    private static JsonElement MatrixOracle()
    {
        using JsonDocument document = FixtureJson.ReadDocument(
            ResponsesChatBridgeFixture.DirectoryPath("matrix-rows.oracle.json"));
        return document.RootElement.Clone();
    }

    private static List<(string Table, string Row)> FixtureRows()
    {
        var rows = new List<(string Table, string Row)>();
        foreach (string path in Directory.EnumerateFiles(
            ResponsesChatBridgeFixture.DirectoryPath(), "*.meta.json", SearchOption.TopDirectoryOnly)
            .Order(StringComparer.Ordinal))
        {
            using JsonDocument meta = FixtureJson.ReadDocument(path);
            JsonElement matrixRow = meta.RootElement.GetProperty("matrixRow");
            rows.Add((matrixRow.GetProperty("table").GetString()!, matrixRow.GetProperty("row").GetString()!));
        }

        return rows;
    }

    private static async Task AssertTable(string table, int expectedCount)
    {
        JsonElement oracle = MatrixOracle();
        List<string> names = oracle.GetProperty(table).EnumerateArray()
            .Select(static item => item.GetString()!).ToList();
        await Assert.That(names.Count).IsEqualTo(expectedCount).Because(table);
        List<string> actual = FixtureRows()
            .Where(item => item.Table == table)
            .Select(static item => item.Row)
            .ToList();
        await Assert.That(actual.Count).IsEqualTo(names.Count).Because($"{table}: one fixture per row");
        await Assert.That(actual.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(actual.Count).Because(table);
        await Assert.That(actual.Order(StringComparer.Ordinal).SequenceEqual(names.Order(StringComparer.Ordinal)))
            .IsTrue()
            .Because($"{table}: fixture rows equal the parsed table");
        foreach (string row in actual)
        {
            await Assert.That(names.Contains(row, StringComparer.Ordinal)).IsTrue()
                .Because($"{table}: fixture names unknown row {row}");
        }
    }

    [Test, Timeout(10_000)]
    public async Task R1RowsMatchFixturesAndTheThreeByThreeTableHasNineCells(CancellationToken ct)
    {
        await Assert.That(ct.IsCancellationRequested).IsFalse();
        await AssertTable("R1", 56);
        JsonElement oracle = MatrixOracle();
        JsonElement matrix = oracle.GetProperty("matrix");
        await Assert.That(matrix.GetArrayLength()).IsEqualTo(9);
        using JsonDocument selection = FixtureJson.ReadDocument(
            ResponsesChatBridgeFixture.DirectoryPath("selection.oracle.json"));
        foreach (JsonElement cell in matrix.EnumerateArray())
        {
            string client = cell.GetProperty("client").GetString()!;
            string wire = cell.GetProperty("wire").GetString()!;
            await Assert.That(selection.RootElement.GetProperty("cells").TryGetProperty($"{client}-{wire}-minimal", out _))
                .IsTrue().Because($"{client}-{wire}");
            await Assert.That(selection.RootElement.GetProperty("cells").TryGetProperty($"{client}-{wire}-tool", out _))
                .IsTrue().Because($"{client}-{wire}");
        }
    }

    [Test, Timeout(10_000)]
    public async Task R2RowsMatchFixtures(CancellationToken ct)
    {
        await Assert.That(ct.IsCancellationRequested).IsFalse();
        await AssertTable("R2", 56);
    }

    [Test, Timeout(10_000)]
    public async Task R3RowsMatchFixtures(CancellationToken ct)
    {
        await Assert.That(ct.IsCancellationRequested).IsFalse();
        await AssertTable("R3", 41);
    }
}
