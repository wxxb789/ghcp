using System.Text.Json;

namespace Ghcp.CodecTests;

public sealed class CrossWireMatrixCoverageTests
{
    private const string EvidenceRoot = "docs/evidence/0010b-cross-wire-cells";

    private static JsonElement Oracle() =>
        CrossWireFixture.Meta(CrossWireEvidence.FilePath(EvidenceRoot + "/probes/matrix-rows.oracle.json"));

    private static List<string> FixtureNames(string relativeRoot, string directory, string[] patterns)
    {
        return CrossWireFixture.Names(Path.Combine(relativeRoot, directory), patterns).ToList();
    }

    private static async Task AssertGroupAsync(
        string group,
        string fixtureRoot,
        string directory,
        string[] patterns,
        int expectedCount,
        CancellationToken ct)
    {
        _ = ct;
        List<string> expected = Oracle().GetProperty(group).EnumerateArray()
            .Select(static item => item.GetString()!)
            .ToList();
        await Assert.That(expected.Count).IsEqualTo(expectedCount).Because(group);
        List<string> actual = FixtureNames(fixtureRoot, directory, patterns);
        await Assert.That(actual.Count).IsEqualTo(expected.Count).Because($"{group}: one fixture per row");
        await Assert.That(actual.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(actual.Count).Because(group);
        await Assert.That(actual.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal)))
            .IsTrue()
            .Because($"{group}: fixture rows differ from the parsed table");
    }

    [Test, Timeout(10_000)]
    public async Task ChatToResponsesRowsMatchFixtures(CancellationToken ct)
    {
        await AssertGroupAsync("ChatToResponses-request", "ChatToResponses", ".", ["*.request.json", "*.cases.json"], 27, ct);
        await AssertGroupAsync("ChatToResponses-response", "ChatToResponses", "response", ["*.upstream.json", "*.cases.json"], 12, ct);
        await AssertGroupAsync("ChatToResponses-stream", "ChatToResponses", "stream", ["*.upstream.sse"], 10, ct);
    }

    [Test, Timeout(10_000)]
    public async Task ChatToMessagesRowsMatchFixtures(CancellationToken ct)
    {
        await AssertGroupAsync("ChatToMessages-request", "ChatToMessages", ".", ["*.request.json", "*.cases.json"], 28, ct);
        await AssertGroupAsync("ChatToMessages-response", "ChatToMessages", "response", ["*.upstream.json", "*.cases.json"], 5, ct);
        await AssertGroupAsync("ChatToMessages-stream", "ChatToMessages", "stream", ["*.upstream.sse"], 5, ct);
    }

    [Test, Timeout(10_000)]
    public async Task ResponsesToMessagesRowsMatchFixtures(CancellationToken ct)
    {
        await AssertGroupAsync("ResponsesToMessages-request", "ResponsesToMessages", ".", ["*.request.json", "*.cases.json"], 21, ct);
        await AssertGroupAsync("ResponsesToMessages-response", "ResponsesToMessages", "response", ["*.upstream.json", "*.cases.json"], 5, ct);
        await AssertGroupAsync("ResponsesToMessages-stream", "ResponsesToMessages", "stream", ["*.upstream.sse"], 5, ct);
    }
}
