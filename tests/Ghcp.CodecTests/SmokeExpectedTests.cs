using System.Runtime.InteropServices;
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

        Dictionary<string, string>? results = ReadResults(root, "smoke", "GHCP_SMOKE_RESULTS");
        if (results is null)
        {
            // A clean local checkout has no generated smoke artifact yet; CI supplies artifacts/smoke.json.
            return;
        }

        // The baseline case is only defined on non-Windows RIDs. If recorded, it must still pass.
        const string offWindows = "m365 token unavailable off Windows";
        if (RuntimeInformation.RuntimeIdentifier.StartsWith("win-", StringComparison.Ordinal) && !results.ContainsKey(offWindows))
        {
            expected.Remove(offWindows);
        }

        string[] failures = Failures(expected, results);
        await Assert.That(failures).IsEmpty().Because(string.Join(Environment.NewLine, failures));
    }
}
