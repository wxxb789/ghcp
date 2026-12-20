using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class MatrixCoverageTests
{
    private const string Request = "Anthropic Request -> OpenAI Request";
    private const string Response = "OpenAI Response -> Anthropic Response";
    private const string Stream = "OpenAI Stream -> Anthropic Stream";

    [Test]
    [Arguments(Request)]
    [Arguments(Response)]
    [Arguments(Stream)]
    [Timeout(10_000)]
    public async Task EveryMatrixRowHasMatchingParityFixtures(string table, CancellationToken ct)
    {
        string fixtures = FixtureJson.FixtureDirectory("AnthropicToChat");
        using JsonDocument document = FixtureJson.ReadDocument(Path.Combine(fixtures, "matrix-rows.oracle.json"));
        Dictionary<string, string> expected = document.RootElement.EnumerateArray()
            .Where(item => item.GetProperty("table").GetString() == table)
            .ToDictionary(item => item.GetProperty("row").GetString()!, item => item.GetProperty("outcome").GetString()!, StringComparer.Ordinal);
        await Assert.That(expected.Count).IsGreaterThan(0).Because(table);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string metaPath in Directory.EnumerateFiles(fixtures, "*.meta.json", SearchOption.AllDirectories))
        {
            using JsonDocument meta = FixtureJson.ReadDocument(metaPath);
            JsonElement fixture = meta.RootElement;
            if (!fixture.TryGetProperty("matrixRow", out JsonElement row) || row.GetProperty("table").GetString() != table)
            {
                continue;
            }

            string feature = row.GetProperty("row").GetString()!;
            string outcome = row.GetProperty("outcome").GetString()!;
            await Assert.That(expected.TryGetValue(feature, out string? expectedOutcome)).IsTrue().Because(metaPath);
            await Assert.That(outcome).IsEqualTo(expectedOutcome).Because(metaPath);
            seen.Add(feature);

            int status = fixture.GetProperty("expectedStatus").GetInt32();
            switch (outcome)
            {
                case "Lossy":
                    await Assert.That(fixture.GetProperty("effects").EnumerateObject().Any(effect => effect.Value.GetInt32() > 0))
                        .IsTrue().Because(metaPath);
                    goto case "Exact";
                case "Exact":
                    await Assert.That(status).IsEqualTo(200).Because(metaPath);
                    break;
                case "Unsupported" when table == Request:
                    await Assert.That(status).IsEqualTo(400).Because(metaPath);
                    await Assert.That(fixture.GetProperty("upstreamCalls").GetInt32()).IsEqualTo(0).Because(metaPath);
                    break;
                case "Unsupported" when table == Response:
                    // This is malformed upstream JSON, not a local request refusal.
                    await Assert.That(status).IsEqualTo(502).Because(metaPath);
                    break;
                default:
                    throw new InvalidDataException($"Unsupported matrix outcome {outcome} for {table} ({metaPath})");
            }
        }

        await Assert.That(seen.SetEquals(expected.Keys)).IsTrue().Because($"Uncovered {table}: {string.Join(", ", expected.Keys.Where(key => !seen.Contains(key)))}");
    }
}
