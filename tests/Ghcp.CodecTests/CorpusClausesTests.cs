using System.Text.Json;
using static Ghcp.CodecTests.TranslationOracleFiles;

namespace Ghcp.CodecTests;

/// <summary>
/// Goal 0007b's clause map and its local check receipt: every Done-when area maps to a test or command,
/// and the receipt's entries and commands equal the map exactly.
/// </summary>
public sealed class CorpusClausesTests
{
    private static readonly string[] RequiredClauses =
    [
        "R-COUNTS", "R-SELFTEST",
        "Done.1.gate", "Done.1.corpus-guard", "Done.1.ci", "Done.1.capture-run", "Done.1.workflow", "Done.1.artifacts",
        "Done.2.minimum", "Done.3.mock", "Done.3.driver", "Done.3.redlog", "Done.4.provenance", "Done.5.selftest",
        "Done.6.counts", "Done.7.mutations", "Done.8.evidence", "Done.9.design", "Done.10.failure",
    ];

    [Test, Timeout(10_000)]
    public async Task MapCoversDoneWhenClausesAndCheckReceiptMatches(CancellationToken ct)
    {
        _ = ct;
        string evidence = Path.Combine(RepoRoot(), "docs", "evidence", "0007b-real-request-corpus");
        using JsonDocument map = FixtureJson.ReadDocument(Path.Combine(evidence, "clauses.json"));
        var tests = new HashSet<(string Clause, string Fqn)>();
        var commands = new HashSet<(string Clause, string Command)>();
        var clauses = new HashSet<string>(StringComparer.Ordinal);

        foreach (JsonElement entry in map.RootElement.EnumerateArray())
        {
            await Assert.That(entry.EnumerateObject().Count()).IsEqualTo(2);
            string clause = entry.GetProperty("clause").GetString()!;
            clauses.Add(clause);
            bool hasTest = entry.TryGetProperty("testFqn", out JsonElement test);
            bool hasCommand = entry.TryGetProperty("command", out JsonElement command);
            await Assert.That(hasTest ^ hasCommand).IsTrue();
            string value = (hasTest ? test : command).GetString()!;
            await Assert.That(string.IsNullOrWhiteSpace(value)).IsFalse();
            await Assert.That(hasTest ? tests.Add((clause, value)) : commands.Add((clause, value))).IsTrue()
                .Because($"{clause}: {value}");
        }

        await Assert.That(string.Join(",", RequiredClauses.Except(clauses).Order(StringComparer.Ordinal))).IsEqualTo("");
        await Assert.That(string.Join(",", clauses.Except(RequiredClauses).Order(StringComparer.Ordinal))).IsEqualTo("");
        await Assert.That(tests.Count).IsGreaterThan(0);
        await Assert.That(commands.Count).IsGreaterThan(0);

        using JsonDocument receipt = FixtureJson.ReadDocument(Path.Combine(evidence, "clauses.check.json"));
        JsonElement check = receipt.RootElement;
        string commit = check.GetProperty("commit").GetString()!;
        await Assert.That(commit.Length == 40 && commit.All(static ch => char.IsAsciiHexDigitLower(ch) || char.IsAsciiDigit(ch))).IsTrue()
            .Because("the receipt commit must be a full lowercase SHA-1");
        await Assert.That(check.GetProperty("runId").ValueKind).IsEqualTo(JsonValueKind.Null)
            .Because("the local check receipt does not claim a CI run");
        await Assert.That(check.GetProperty("runAttempt").ValueKind).IsEqualTo(JsonValueKind.Null);
        await Assert.That(check.GetProperty("reports").GetArrayLength()).IsEqualTo(0);

        var checkedTests = new HashSet<(string Clause, string Fqn)>();
        foreach (JsonElement entry in check.GetProperty("entries").EnumerateArray())
        {
            await Assert.That(entry.EnumerateObject().Count()).IsEqualTo(3);
            await Assert.That(entry.GetProperty("outcome").GetString()).IsEqualTo("Passed");
            checkedTests.Add((entry.GetProperty("clause").GetString()!, entry.GetProperty("testFqn").GetString()!));
        }
        var checkedCommands = new HashSet<(string Clause, string Command)>();
        foreach (JsonElement entry in check.GetProperty("commands").EnumerateArray())
        {
            await Assert.That(entry.EnumerateObject().Count()).IsEqualTo(2);
            checkedCommands.Add((entry.GetProperty("clause").GetString()!, entry.GetProperty("command").GetString()!));
        }

        await Assert.That(checkedTests.SetEquals(tests)).IsTrue().Because("receipt entries must equal clauses.json test mappings");
        await Assert.That(checkedCommands.SetEquals(commands)).IsTrue().Because("receipt commands must equal clauses.json command mappings");
        await Assert.That(check.GetProperty("checks").GetArrayLength()).IsGreaterThan(0);
        foreach (JsonElement item in check.GetProperty("checks").EnumerateArray())
        {
            string name = item.GetProperty("name").GetString() ?? "";
            await Assert.That(name).IsNotEmpty();
            await Assert.That(item.GetProperty("passed").GetBoolean()).IsTrue().Because(name);
        }
    }
}
