using System.Text.Json;
using static Ghcp.CodecTests.TranslationEvidenceCases;

namespace Ghcp.CodecTests;

public sealed class SelfTestCoverageTests
{
    [Test, Timeout(10_000)]
    public async Task EveryContractCasePassed(CancellationToken ct)
    {
        string root = TranslationOracleFiles.RepoRoot();
        string[] requiredRuleIds =
        [
            "chatwire-max-tokens", "chat-extension-literal", "gpt5-literal", "pending-text", "removed-symbol",
            "issue-path-root", "number-format", "adapter-count", "test-timeout",
        ];
        using JsonDocument rules = FixtureJson.ReadDocument(Path.Combine(root, ".harness", "source-literal-rules.json"));
        string[] missingRules = requiredRuleIds.Except(
            rules.RootElement.EnumerateArray().Select(rule => rule.GetProperty("id").GetString()
                ?? throw new InvalidDataException("Source-literal rule IDs must be strings.")),
            StringComparer.Ordinal).ToArray();
        await Assert.That(missingRules).IsEmpty().Because($"Missing source-literal rules: {string.Join(", ", missingRules)}");

        using JsonDocument literal = FixtureJson.ReadDocument(EvidencePath(root, "selftest-expected.json"));
        HashSet<string> expected = Names(literal);
        await Assert.That(expected.Count).IsGreaterThan(0);
        expected.UnionWith(requiredRuleIds.Select(id => "source-literal-guard." + id));

        if (ReadResults(root, "selftest", "GHCP_SELFTEST_RESULTS") is { } results)
        {
            string[] failures = Failures(expected, results.Cases);
            await Assert.That(failures).IsEmpty().Because(string.Join(Environment.NewLine, failures));
        }
    }
}
