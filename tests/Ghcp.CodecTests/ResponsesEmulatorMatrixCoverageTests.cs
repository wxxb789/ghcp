using System.Text.Json;

namespace Ghcp.CodecTests;

[Timeout(10_000)]
public sealed class ResponsesEmulatorMatrixCoverageTests
{
    private static string[] FixtureNames(string file, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using JsonDocument document = JsonDocument.Parse(
            File.ReadAllBytes(ResponsesEmulatorFixture.FixturePath(file)));
        return [.. document.RootElement.EnumerateArray().Select(static row => row.GetProperty("name").GetString()!)];
    }

    [Test, Timeout(10_000)]
    public async Task CodecRowTablesMatchFixtureCases(CancellationToken ct)
    {
        using JsonDocument matrix = JsonDocument.Parse(await File.ReadAllBytesAsync(
            ResponsesEmulatorEvidence.FilePath(ResponsesEmulatorEvidence.ProbesRoot + "/matrix-rows.oracle.json"), ct));
        JsonElement root = matrix.RootElement;
        string[] prepare = [.. root.GetProperty("prepare").EnumerateArray().Select(static item => item.GetString()!)];
        string[] decorate = [.. root.GetProperty("decorate").EnumerateArray().Select(static item => item.GetString()!)];
        string[] resources = [.. root.GetProperty("resources").EnumerateArray().Select(static item => item.GetString()!)];
        string[] inputTokens = [.. root.GetProperty("inputTokens").EnumerateArray().Select(static item => item.GetString()!)];

        await Assert.That(FixtureNames("prepare-cases.json", ct).SequenceEqual(prepare)).IsTrue();
        await Assert.That(FixtureNames("decorate-cases.json", ct).SequenceEqual(decorate)).IsTrue();
        await Assert.That(FixtureNames("resource-cases.json", ct).SequenceEqual(resources)).IsTrue();
        await Assert.That(FixtureNames("input-tokens-cases.json", ct).SequenceEqual(inputTokens)).IsTrue();
        await Assert.That(prepare.Length).IsEqualTo(24);
        await Assert.That(decorate.Length).IsEqualTo(14);
        await Assert.That(resources.Length).IsEqualTo(13);
        await Assert.That(inputTokens.Length).IsEqualTo(12);
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    [Test, Timeout(10_000)]
    public async Task HostRowTableMatchesTestMethods(CancellationToken ct)
    {
        using JsonDocument matrix = JsonDocument.Parse(await File.ReadAllBytesAsync(
            ResponsesEmulatorEvidence.FilePath(ResponsesEmulatorEvidence.ProbesRoot + "/matrix-rows.oracle.json"), ct));
        string[] table = [.. matrix.RootElement.GetProperty("host").EnumerateArray()
            .Select(static item => item.GetString()!)];
        string source = await File.ReadAllTextAsync(
            ResponsesEmulatorEvidence.FilePath("tests/Ghcp.HostTests/ResponsesEmulatorParityTests.cs"), ct);
        string sourceCells = await File.ReadAllTextAsync(
            ResponsesEmulatorEvidence.FilePath("tests/Ghcp.HostTests/ResponsesEmulatorParityTests.CellsTests.cs"), ct);
        string[] methods = [.. ExtractTestMethodNames(source), .. ExtractTestMethodNames(sourceCells)];
        await Assert.That(table.Length).IsEqualTo(24);
        await Assert.That(methods.Length).IsEqualTo(24);
        await Assert.That(table.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(24);
        await Assert.That(table.SequenceEqual(methods)).IsTrue().Because(string.Join(",", methods));
        await Assert.That(ct.IsCancellationRequested).IsFalse();
    }

    private static string[] ExtractTestMethodNames(string source)
    {
        var names = new List<string>();
        int offset = 0;
        while (true)
        {
            int test = source.IndexOf("[Test", offset, StringComparison.Ordinal);
            if (test < 0)
            {
                break;
            }

            int declaration = source.IndexOf("public async Task ", test, StringComparison.Ordinal);
            if (declaration < 0)
            {
                break;
            }

            int start = declaration + "public async Task ".Length;
            int end = source.IndexOf('(', start);
            if (end > start)
            {
                names.Add(source[start..end]);
            }

            offset = end > 0 ? end : declaration + 1;
        }

        return [.. names];
    }
}
