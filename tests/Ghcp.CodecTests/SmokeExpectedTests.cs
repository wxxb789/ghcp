using System.Text.Json;
using static Ghcp.CodecTests.TranslationEvidenceCases;

namespace Ghcp.CodecTests;

public sealed class SmokeExpectedTests
{
    [Test, Timeout(10_000)]
    public async Task EveryContractCasePassed(CancellationToken ct)
    {
        string root = TranslationOracleFiles.RepoRoot();
        using JsonDocument literal = FixtureJson.ReadDocument(EvidencePath(root, "smoke-expected.json"));
        HashSet<string> expected = Names(literal);
        await Assert.That(expected.Count).IsGreaterThan(0);

        if (ReadResults(root, "smoke", "GHCP_SMOKE_RESULTS") is not { } report)
        {
            // A clean local checkout has no generated smoke artifact yet; CI supplies artifacts/smoke.json.
            return;
        }

        if (report.Rid is "win-x64" or "win-arm64" && !report.Cases.ContainsKey("m365 token unavailable off Windows"))
        {
            expected.Remove("m365 token unavailable off Windows");
        }

        string[] failures = Failures(expected, report.Cases);
        await Assert.That(failures).IsEmpty().Because(string.Join(Environment.NewLine, failures));
    }
}
