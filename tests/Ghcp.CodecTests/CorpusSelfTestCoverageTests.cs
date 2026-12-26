using System.Text.Json;
using static Ghcp.CodecTests.TranslationOracleFiles;

namespace Ghcp.CodecTests;

/// <summary>
/// Goal 0007b's hand-committed self-test contract: every listed case must be present and passing in the
/// recorded self-test run, and the coverage floors of item 5 must hold.
/// </summary>
public sealed class CorpusSelfTestCoverageTests
{
    private const string Goal = "0007b-real-request-corpus";

    private static readonly string[] ContentClasses =
    [
        "corpus-guard.non-json", "corpus-guard.host", "corpus-guard.email", "corpus-guard.home-path",
        "corpus-guard.key-prefix", "corpus-guard.jwt", "corpus-guard.auth-header", "corpus-guard.blob",
        "corpus-guard.email-escaped", "corpus-guard.home-path-escaped",
    ];

    private static readonly string[] MinimumCases =
    [
        "corpus-guard.minimum.synthetic-only", "corpus-guard.minimum.39-real",
        "corpus-guard.minimum.40-real-49-unique", "corpus-guard.minimum.duplicates",
        "corpus-guard.minimum.at-threshold",
    ];

    [Test, Timeout(10_000)]
    public async Task EveryContractCasePassed(CancellationToken ct)
    {
        _ = ct;
        string root = RepoRoot();
        string evidence = Path.Combine(root, "docs", "evidence", Goal);
        using JsonDocument literal = FixtureJson.ReadDocument(Path.Combine(evidence, "selftest-expected.json"));
        string[] expected = literal.RootElement.EnumerateArray()
            .Select(static item => item.GetString() ?? throw new InvalidDataException("Self-test names must be strings."))
            .ToArray();
        await Assert.That(expected.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(expected.Length);
        await Assert.That(expected.Length).IsGreaterThan(0);

        foreach (string name in ContentClasses.Concat(MinimumCases))
        {
            await Assert.That(expected.Contains(name, StringComparer.Ordinal)).IsTrue().Because(name);
        }

        await Assert.That(expected.Count(static name => name.StartsWith("corpus-guard.manifest.", StringComparison.Ordinal)))
            .IsGreaterThanOrEqualTo(9);
        await Assert.That(expected.Count(static name => name.StartsWith("corpus-capture.unlisted.", StringComparison.Ordinal)))
            .IsGreaterThanOrEqualTo(12);
        await Assert.That(expected.Any(static name => name.StartsWith("parsers-only.", StringComparison.Ordinal))).IsTrue()
            .Because("every new or changed harness, test and tool file needs a parsers-only case");
        string baseline = await TranslationEvidenceGit.Revision(root, ct, "merge-base", "HEAD", "origin/main");
        string head = await TranslationEvidenceGit.Revision(root, ct, "rev-parse", "HEAD");
        if (baseline != head)
        {
            string[] changed = (await TranslationEvidenceGit.AddedOrModifiedPaths(root, baseline, ct))
                .Where(static path => path.StartsWith(".harness/", StringComparison.Ordinal)
                    || path.StartsWith("tests/", StringComparison.Ordinal)
                    || path.StartsWith("tools/", StringComparison.Ordinal))
                .Where(static path => Path.GetExtension(path) is ".fs" or ".fsi" or ".fsx" or ".cs")
                .Select(static path => "parsers-only." + path)
                .Order(StringComparer.Ordinal)
                .ToArray();
            string[] listed = expected.Where(static name => name.StartsWith("parsers-only.", StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
                .ToArray();
            await Assert.That(string.Join(",", listed)).IsEqualTo(string.Join(",", changed))
                .Because("the parsers-only literal must name every changed harness, test and tool source file");

            using JsonDocument parsers = FixtureJson.ReadDocument(Path.Combine(evidence, "selftest-parsers-only.json"));
            string[] harnessFiles = parsers.RootElement.EnumerateArray()
                .Select(static item => "parsers-only." + item.GetString()!)
                .Order(StringComparer.Ordinal)
                .ToArray();
            await Assert.That(string.Join(",", harnessFiles)).IsEqualTo(string.Join(",", listed))
                .Because("the harness parsers-only file list must equal the contract literal");
        }

        string resultsPath = Environment.GetEnvironmentVariable("GHCP_SELFTEST_RESULTS")
            ?? (File.Exists(Path.Combine(root, "artifacts", "selftest.json"))
                ? Path.Combine(root, "artifacts", "selftest.json")
                : Path.Combine(evidence, "selftest.json"));
        using JsonDocument results = FixtureJson.ReadDocument(resultsPath);
        var cases = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (JsonElement item in results.RootElement.GetProperty("cases").EnumerateArray())
        {
            string name = item.GetProperty("name").GetString()!;
            bool notRun = item.TryGetProperty("notRun", out JsonElement skipped) && skipped.GetBoolean();
            bool passed = item.GetProperty("passed").GetBoolean() && !notRun;
            if (!cases.TryAdd(name, passed))
            {
                throw new InvalidDataException($"Duplicate self-test case {name} in {resultsPath}.");
            }
        }

        string[] missing = expected
            .Where(name => !cases.TryGetValue(name, out bool passed) || !passed)
            .Order(StringComparer.Ordinal)
            .ToArray();
        await Assert.That(missing).IsEmpty().Because($"Missing or failed 0007b self-test cases: {string.Join(", ", missing)}");
    }
}
